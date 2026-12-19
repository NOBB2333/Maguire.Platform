<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import DynamicOperationForm, {
  type OperationDraftOutput,
} from '../components/DynamicOperationForm.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  CoverageKind,
  OperationReceipt,
  PlanExecutionDecision,
  PlanSummary,
} from '../types/platform'
import { formatCoverageLabel, formatUtc, stateBadgeClass } from '../utils/format'

const props = defineProps<{ planId?: string }>()
const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()

const activePlanId = computed(
  () => props.planId ?? (typeof route.params.planId === 'string' ? route.params.planId : ''),
)

const plans = ref<PlanSummary[]>([])
const plansCursor = ref<string | null>(null)
const plansHasMore = ref(false)
const coverage = ref<CoverageKind>('legacy-id-only')
const spiderFilter = ref(typeof route.query.spiderId === 'string' ? route.query.spiderId : '')
const enabledFilter = ref('')

const selectedPlan = ref<PlanSummary | null>(null)
const executions = ref<PlanExecutionDecision[]>([])
const execCursor = ref<string | null>(null)
const execHasMore = ref(false)
const execCursorStack = ref<Array<string | undefined>>([undefined])

const loading = ref(false)
const execLoading = ref(false)
const saving = ref(false)
const error = ref('')
const notice = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)

const showEditor = ref(false)
const editorDraft = ref<OperationDraftOutput | null>(null)

const planForm = reactive({
  planId: '',
  scheduleKind: 'Cron' as 'Cron' | 'Interval' | 'OneShot',
  cronExpression: '0 * * * *',
  intervalSeconds: 3600,
  oneShotAtUtc: '',
  timeZoneId: 'UTC',
  misfirePolicy: 'Skip',
  overlapPolicy: 'Skip',
  enabled: true,
})

const canControl = computed(() => workspace.hasPermission('runs:control'))

async function loadPlans() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const res = await platformApi.listPlans({
      tenantId: workspace.tenantId.value || undefined,
      spiderId: spiderFilter.value.trim() || undefined,
      enabled: enabledFilter.value === '' ? undefined : enabledFilter.value === 'true',
      limit: 50,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    plans.value = Array.isArray(res.items) ? res.items : []
    plansCursor.value = res.nextCursor ?? null
    plansHasMore.value = Boolean(res.hasMore && res.nextCursor)
    coverage.value = res.coverage ?? 'complete'
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      coverage.value = 'legacy-id-only'
      plans.value = []
      notice.value = '当前 Host 未提供 F02 /plans 列表接口，仍可按 Plan ID 查看、创建或启停计划。'
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadPlanDetail(planId: string, targetExecCursor?: string, resetStack = false) {
  const epoch = workspace.contextEpoch.value
  execLoading.value = true
  error.value = ''
  if (resetStack) {
    execCursorStack.value = [undefined]
    targetExecCursor = undefined
  }
  try {
    const plan = await platformApi.getPlan(planId)
    if (!workspace.isCurrentEpoch(epoch)) return
    selectedPlan.value = plan
    planForm.planId = plan.planId
    planForm.timeZoneId = plan.timeZoneId || 'UTC'
    planForm.enabled = plan.enabled
    planForm.cronExpression = plan.cronExpression ?? ''
    if (plan.intervalMs) {
      planForm.scheduleKind = 'Interval'
      planForm.intervalSeconds = Math.round(plan.intervalMs / 1000)
    } else if (plan.oneShotAtUtc) {
      planForm.scheduleKind = 'OneShot'
      planForm.oneShotAtUtc = plan.oneShotAtUtc
    } else {
      planForm.scheduleKind = 'Cron'
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  }

  try {
    const execPage = await platformApi.listPlanExecutions(planId, {
      cursor: targetExecCursor,
      limit: 50,
    })
    if (!workspace.isCurrentEpoch(epoch)) return
    executions.value = Array.isArray(execPage.items) ? execPage.items : []
    execCursor.value = execPage.nextCursor ?? null
    execHasMore.value = Boolean(execPage.hasMore && execPage.nextCursor)
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      executions.value = []
      execHasMore.value = false
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      execLoading.value = false
    }
  }
}

async function createOrSavePlan() {
  const draft = editorDraft.value
  if (!planForm.planId.trim()) {
    error.value = '请输入 Plan ID'
    return
  }
  if (!draft || !draft.valid) {
    error.value = draft?.errors.join('；') || '请完善 Spider / Operation / 输入参数'
    return
  }

  saving.value = true
  error.value = ''
  notice.value = ''
  try {
    const payload: Record<string, unknown> = {
      planId: planForm.planId.trim(),
      spiderId: draft.spiderId,
      spiderVersion: draft.spiderVersion || undefined,
      dataSourceId: draft.dataSourceId || undefined,
      targetOperation: draft.operationId,
      input: draft.inputs[0] ?? {},
      timeZoneId: planForm.timeZoneId.trim() || 'UTC',
      misfirePolicy: planForm.misfirePolicy,
      overlapPolicy: planForm.overlapPolicy,
      enabled: planForm.enabled,
    }
    if (planForm.scheduleKind === 'Cron') {
      payload.cronExpression = planForm.cronExpression.trim()
    } else if (planForm.scheduleKind === 'Interval') {
      payload.intervalMs = Math.max(1000, Math.round(Number(planForm.intervalSeconds) * 1000))
    } else {
      payload.oneShotAtUtc = planForm.oneShotAtUtc.trim()
    }

    await platformApi.createPlan(payload)
    notice.value = `计划 ${planForm.planId.trim()} 已提交创建。`
    showEditor.value = false
    await loadPlans()
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  } finally {
    saving.value = false
  }
}

async function toggleEnabled(planId: string, enabled: boolean) {
  error.value = ''
  notice.value = ''
  saving.value = true
  try {
    await platformApi.patchPlan(planId, { enabled })
    notice.value = `计划 ${planId} 已${enabled ? '启用' : '停用'}（仅影响未来触发时点，不中断已启动 Run）。`
    await loadPlans()
    if (activePlanId.value === planId) {
      await loadPlanDetail(planId)
    }
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  } finally {
    saving.value = false
  }
}

async function triggerNow(planId: string) {
  error.value = ''
  receipt.value = null
  notice.value = ''
  try {
    const res = await platformApi.triggerPlanNowWithReceipt(planId)
    receipt.value = res
    if (res.state !== 'pending_confirmation') {
      const createdRunId = res.data?.binding?.runId
      notice.value = createdRunId
        ? `已手动触发独立运行 Run ${createdRunId}（来源：ManualPlanTrigger，原定时游标未移动）。`
        : '已手动触发独立运行（原定时游标未移动）。'
      if (activePlanId.value === planId) {
        await loadPlanDetail(planId, undefined, true)
      }
    }
  } catch (e) {
    if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  }
}

function openPlan(planId: string) {
  void router.push({ name: 'plan-detail', params: { planId } })
}

function nextExecPage() {
  if (!execCursor.value || !activePlanId.value) return
  execCursorStack.value.push(execCursor.value)
  void loadPlanDetail(activePlanId.value, execCursor.value)
}

function prevExecPage() {
  if (execCursorStack.value.length <= 1 || !activePlanId.value) return
  execCursorStack.value.pop()
  const prev = execCursorStack.value[execCursorStack.value.length - 1]
  void loadPlanDetail(activePlanId.value, prev)
}

function loadNextPlans() {
  if (!plansCursor.value) return
  void platformApi
    .listPlans({
      tenantId: workspace.tenantId.value || undefined,
      spiderId: spiderFilter.value.trim() || undefined,
      enabled: enabledFilter.value === '' ? undefined : enabledFilter.value === 'true',
      cursor: plansCursor.value,
      limit: 50,
    })
    .then((res) => {
      plans.value = [...plans.value, ...res.items]
      plansCursor.value = res.nextCursor ?? null
      plansHasMore.value = Boolean(res.hasMore && res.nextCursor)
    })
    .catch((e) => {
      if (!isAbortLikeError(e)) error.value = (e as Error).message
    })
}

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], () => {
  void loadPlans()
  if (activePlanId.value) {
    void loadPlanDetail(activePlanId.value, undefined, true)
  }
})
watch(activePlanId, (next) => {
  if (next) {
    void loadPlanDetail(next, undefined, true)
  } else {
    selectedPlan.value = null
    executions.value = []
  }
})

onMounted(() => {
  void loadPlans()
  if (activePlanId.value) {
    void loadPlanDetail(activePlanId.value, undefined, true)
  }
})
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>
    <div v-if="notice" class="notice-banner notice-info">{{ notice }}</div>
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
          <h3 class="card-title" style="margin: 0">P05 · 采集计划与触发决策历史</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(coverage) }}
            </span>
            · 「立即执行」为显式手动来源，按当前授权创建独立运行且不移动 Cron 定时游标。
          </p>
        </div>
        <div class="form-row">
          <input v-model="spiderFilter" placeholder="按 Spider ID 筛选" />
          <select v-model="enabledFilter">
            <option value="">全部状态</option>
            <option value="true">启用</option>
            <option value="false">停用</option>
          </select>
          <button type="button" class="btn" :disabled="loading" @click="loadPlans">查询</button>
          <button v-if="canControl" type="button" class="btn btn-primary" @click="showEditor = !showEditor">
            {{ showEditor ? '收起编辑器' : '新建计划' }}
          </button>
        </div>
      </div>
    </div>

    <!-- Plan Create / Reuse P04 Dynamic Operation Form -->
    <div v-if="showEditor && canControl" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <h3 class="card-title" style="margin: 0">创建 / 配置采集计划（复用 P04 通用参数编辑器）</h3>
      <div class="form-grid">
        <div class="form-field">
          <label for="plan-id">Plan ID *</label>
          <input id="plan-id" v-model="planForm.planId" placeholder="例如 plan-news-hourly" />
        </div>
        <div class="form-field">
          <label for="plan-kind">调度类型</label>
          <select id="plan-kind" v-model="planForm.scheduleKind">
            <option value="Cron">Cron 表达式</option>
            <option value="Interval">固定间隔 (Interval)</option>
            <option value="OneShot">单次执行 (OneShot)</option>
          </select>
        </div>
        <div v-if="planForm.scheduleKind === 'Cron'" class="form-field">
          <label for="plan-cron">Cron 表达式</label>
          <input id="plan-cron" v-model="planForm.cronExpression" placeholder="0 * * * *" />
        </div>
        <div v-else-if="planForm.scheduleKind === 'Interval'" class="form-field">
          <label for="plan-interval">间隔秒数</label>
          <input id="plan-interval" v-model.number="planForm.intervalSeconds" type="number" min="10" />
        </div>
        <div v-else class="form-field">
          <label for="plan-oneshot">单次执行时间 (UTC ISO)</label>
          <input id="plan-oneshot" v-model="planForm.oneShotAtUtc" placeholder="2026-12-20T08:00:00Z" />
        </div>
        <div class="form-field">
          <label for="plan-tz">时区 (IANA)</label>
          <input id="plan-tz" v-model="planForm.timeZoneId" placeholder="UTC / Asia/Shanghai" />
        </div>
        <div class="form-field">
          <label for="plan-overlap">重叠策略</label>
          <select id="plan-overlap" v-model="planForm.overlapPolicy">
            <option value="Skip">Skip（跳过）</option>
            <option value="Queue">Queue（排队）</option>
            <option value="Allow">Allow（并行）</option>
            <option value="Replace">Replace（替换）</option>
          </select>
        </div>
        <div class="form-field">
          <label for="plan-misfire">错失策略</label>
          <select id="plan-misfire" v-model="planForm.misfirePolicy">
            <option value="Skip">Skip</option>
            <option value="FireOnce">FireOnce</option>
            <option value="CatchUp">CatchUp</option>
          </select>
        </div>
      </div>

      <DynamicOperationForm
        :initial-spider-id="spiderFilter || undefined"
        :initial-version="typeof route.query.spiderVersion === 'string' ? route.query.spiderVersion : undefined"
        :allow-batch="false"
        require-data-source
        @change="editorDraft = $event"
      />

      <div class="split-row">
        <label class="stat-inline"><input v-model="planForm.enabled" type="checkbox" /> 创建后启用</label>
        <div class="form-row">
          <button type="button" class="btn" @click="showEditor = false">取消</button>
          <button type="button" class="btn btn-primary" :disabled="saving || !editorDraft?.valid" @click="createOrSavePlan">
            {{ saving ? '保存中…' : '提交计划' }}
          </button>
        </div>
      </div>
    </div>

    <!-- Plan List Table -->
    <div class="card">
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Plan ID</th>
              <th>Spider / Operation</th>
              <th>调度配置 / 时区</th>
              <th>状态</th>
              <th>下次运行 (UTC)</th>
              <th>最近触发</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in plans" :key="p.planId">
              <td>
                <button type="button" class="link-btn" @click="openPlan(p.planId)">
                  <code>{{ p.planId }}</code>
                </button>
              </td>
              <td>
                <div>{{ p.spiderId }} <span v-if="p.spiderVersion" class="muted-inline">v{{ p.spiderVersion }}</span></div>
                <div class="muted-inline"><code>{{ p.targetOperation || '-' }}</code></div>
              </td>
              <td>
                <div>
                  <code v-if="p.cronExpression">{{ p.cronExpression }}</code>
                  <code v-else-if="p.intervalMs">每 {{ Math.round(p.intervalMs / 1000) }}s</code>
                  <code v-else-if="p.oneShotAtUtc">单次 {{ formatUtc(p.oneShotAtUtc) }}</code>
                  <span v-else>-</span>
                </div>
                <div class="muted-inline">{{ p.timeZoneId || 'UTC' }}</div>
              </td>
              <td>
                <span class="badge" :class="p.enabled ? 'badge-ok' : 'badge-neutral'">
                  {{ p.enabled ? '启用' : '停用' }}
                </span>
              </td>
              <td>{{ formatUtc(p.nextRunAtUtc) }}</td>
              <td>
                <div>{{ formatUtc(p.lastTriggeredAtUtc) }}</div>
                <RouterLink
                  v-if="p.lastRunId"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: p.lastRunId } }"
                >
                  <code>{{ p.lastRunId }}</code>
                </RouterLink>
              </td>
              <td>
                <div class="cell-actions">
                  <button type="button" class="btn btn-sm" @click="openPlan(p.planId)">触发历史</button>
                  <template v-if="canControl">
                    <button type="button" class="btn btn-sm btn-primary" @click="triggerNow(p.planId)">
                      立即执行 (手动)
                    </button>
                    <button type="button" class="btn btn-sm" @click="toggleEnabled(p.planId, !p.enabled)">
                      {{ p.enabled ? '停用' : '启用' }}
                    </button>
                  </template>
                </div>
              </td>
            </tr>
            <tr v-if="!loading && plans.length === 0">
              <td colspan="7" class="muted-inline">暂无计划记录（可点击「新建计划」或使用 ID 查询）</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-if="plansHasMore" class="form-row" style="justify-content: flex-end; margin-top: 10px">
        <button type="button" class="btn btn-sm" @click="loadNextPlans">加载更多</button>
      </div>
    </div>

    <!-- Plan Detail & Execution Decisions -->
    <div v-if="activePlanId" class="card" style="display: flex; flex-direction: column; gap: 12px">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">
            计划详情与触发决策：<code>{{ activePlanId }}</code>
          </h3>
          <p class="muted-note">
            跳过或失败的触发时点仅记录原因，不会创建虚假 Run；点击有效 Run ID 直达 P04 运行详情。
          </p>
        </div>
        <div class="form-row">
          <button
            v-if="canControl"
            type="button"
            class="btn btn-primary btn-sm"
            @click="triggerNow(activePlanId)"
          >
            立即执行 (手动触发，保留游标)
          </button>
          <RouterLink class="btn btn-sm" :to="{ name: 'plans' }">收起详情</RouterLink>
        </div>
      </div>

      <div v-if="selectedPlan" class="kpi-grid">
        <div class="kpi-card">
          <div class="kpi-label">Spider / 版本</div>
          <div class="kpi-value-sm">{{ selectedPlan.spiderId }} ({{ selectedPlan.spiderVersion || 'default' }})</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">状态 / 时区</div>
          <div class="kpi-value-sm">{{ selectedPlan.enabled ? '启用' : '停用' }} / {{ selectedPlan.timeZoneId }}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">下次触发 (UTC)</div>
          <div class="kpi-value-sm">{{ formatUtc(selectedPlan.nextRunAtUtc) }}</div>
        </div>
        <div class="kpi-card">
          <div class="kpi-label">重叠 / 错失策略</div>
          <div class="kpi-value-sm">{{ selectedPlan.overlapPolicy || '-' }} / {{ selectedPlan.misfirePolicy || '-' }}</div>
        </div>
      </div>

      <div class="split-row">
        <h4 class="sub-heading" style="margin: 0">触发决策记录 (F02 /plans/{id}/executions)</h4>
        <div class="form-row">
          <button type="button" class="btn btn-sm" :disabled="execLoading || execCursorStack.length <= 1" @click="prevExecPage">
            上一页
          </button>
          <button type="button" class="btn btn-sm" :disabled="execLoading || !execHasMore" @click="nextExecPage">
            下一页
          </button>
        </div>
      </div>

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>计划时点 (UTC)</th>
              <th>决策结果</th>
              <th>来源</th>
              <th>跳过 / 失败原因</th>
              <th>关联 Run</th>
              <th>Fire ID</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="ex in executions" :key="ex.executionId">
              <td>{{ formatUtc(ex.scheduledFireUtc) }}</td>
              <td><span class="badge" :class="stateBadgeClass(ex.decision)">{{ ex.decision }}</span></td>
              <td>{{ ex.sourceKind || 'Schedule' }}</td>
              <td>{{ ex.reason || '-' }}</td>
              <td>
                <RouterLink
                  v-if="ex.runId"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: ex.runId } }"
                >
                  <code>{{ ex.runId }}</code>
                </RouterLink>
                <span v-else class="muted-inline">无运行（未伪造）</span>
              </td>
              <td><code>{{ ex.fireId || '-' }}</code></td>
            </tr>
            <tr v-if="!execLoading && executions.length === 0">
              <td colspan="6" class="muted-inline">暂无触发决策记录</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>
