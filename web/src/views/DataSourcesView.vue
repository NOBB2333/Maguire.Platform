<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  AuthorizedDataSource,
  CoverageKind,
  OperationReceipt,
  ResourceQuotaSnapshot,
  ResourcesSnapshotResponse,
} from '../types/platform'
import { formatCoverageLabel, formatNumber, formatUtc, stateBadgeClass } from '../utils/format'

const props = defineProps<{ tenantId?: string }>()
const workspace = useWorkspaceContext()
const activeTenantId = computed(() => props.tenantId ?? workspace.tenantId.value)

const items = ref<AuthorizedDataSource[]>([])
const snapshot = ref<ResourcesSnapshotResponse | null>(null)
const coverage = ref<CoverageKind>('legacy-id-only')
const selectedScopeKey = ref<string>('')
const loading = ref(false)
const saving = ref(false)
const error = ref('')
const receipt = ref<OperationReceipt<unknown> | null>(null)

// DataSource form
const form = reactive({
  dataSourceId: '',
  name: '',
  allowedDomainsText: '',
  maxConcurrency: 6,
  maxRequestsPerSecond: 120,
  protocolAuthorizationNote: '',
  secretRef: '',
  signingSecret: '',
})

// Policy edit modal
const editingPolicy = ref<ResourceQuotaSnapshot | null>(null)
const policyEditForm = reactive({
  maxConcurrency: 1,
  maxRequestsPerSecond: '' as string | number,
  reason: 'Operator quota update',
})

const canWrite = computed(() => workspace.hasPermission('datasources:write'))

const policies = computed<ResourceQuotaSnapshot[]>(() => snapshot.value?.policies ?? [])

const selectedPolicy = computed<ResourceQuotaSnapshot | null>(() => {
  if (!selectedScopeKey.value) return policies.value[0] ?? null
  return (
    policies.value.find((p) => `${p.scope}:${p.scopeId}` === selectedScopeKey.value) ??
    policies.value[0] ??
    null
  )
})

// Grouped bar chart comparing limits WITHOUT ever summing Global + Source together!
const quotaBarOptions = computed<Options>(() => {
  const list = policies.value
  const categories = list.map((p) => `${p.scope}:${p.scopeId}`)
  const makePoints = (extractor: (p: ResourceQuotaSnapshot) => number | null | undefined, label: string) =>
    list.map((p) => ({
      y: extractor(p) ?? 0,
      custom: {
        detail: `${label} · 修订 v${p.policyRevision} · 勿跨层级累加`,
        drilldown: {
          targetRouteName: 'activity' as const,
          query: {
            ...(p.scope.toLowerCase() === 'source' ? { sourceId: p.scopeId } : {}),
            ...(p.scope.toLowerCase() === 'spider' ? { spiderId: p.scopeId } : {}),
          },
          asOfUtc: snapshot.value?.asOfUtc || undefined,
          sourceCard: 'quota-bar-chart',
          label: `${p.scope}:${p.scopeId}`,
        },
      },
    }))

  return {
    xAxis: { categories, title: { text: '作用域（各层级独立约束，不相加）' } },
    yAxis: { title: { text: '并发许可数' }, allowDecimals: false, min: 0 },
    plotOptions: {
      bar: { grouping: true },
    },
    series: [
      { type: 'bar', name: '目标上限 (Max)', color: '#1d4ed8', data: makePoints((p) => p.maxConcurrency, '上限') },
      { type: 'bar', name: '当前已授权 (Granted)', color: '#0284c7', data: makePoints((p) => p.currentGranted, '已授权') },
      { type: 'bar', name: '在用 (InUse)', color: '#16a34a', data: makePoints((p) => p.inUse, '在用') },
      { type: 'bar', name: '冻结 (Frozen)', color: '#d97706', data: makePoints((p) => p.frozen, '冻结') },
    ],
  }
})

async function load() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const [dsRes, snapRes] = await Promise.all([
      platformApi.listDataSources(),
      platformApi.getResourcesSnapshot({ tenantId: activeTenantId.value || undefined }).catch((err) => {
        if (isAbortLikeError(err)) throw err
        if (isEndpointUnavailableError(err)) return null
        throw err
      }),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    items.value = dsRes.items
    snapshot.value = snapRes
    coverage.value = snapRes?.coverage ?? 'legacy-id-only'
    if (snapRes?.policies.length && !selectedScopeKey.value) {
      selectedScopeKey.value = `${snapRes.policies[0].scope}:${snapRes.policies[0].scopeId}`
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function submitDataSource() {
  error.value = ''
  const dataSourceId = form.dataSourceId.trim()
  const name = form.name.trim()
  const allowedDomains = form.allowedDomainsText.split(',').map((s) => s.trim()).filter(Boolean)
  const protocolAuthorizationNote = form.protocolAuthorizationNote.trim()
  const maxConcurrency = Number(form.maxConcurrency)
  const maxRequestsPerSecond = Number(form.maxRequestsPerSecond)

  if (!dataSourceId || !name || !allowedDomains.length || !protocolAuthorizationNote) {
    error.value = '请完整填写数据源 ID、名称、允许域名与协议授权说明。'
    return
  }
  if (!Number.isFinite(maxConcurrency) || maxConcurrency <= 0 || !Number.isFinite(maxRequestsPerSecond) || maxRequestsPerSecond <= 0) {
    error.value = '并发上限与 RPS 上限必须大于 0。'
    return
  }

  saving.value = true
  try {
    await platformApi.upsertDataSource({
      dataSourceId,
      tenantId: activeTenantId.value,
      name,
      allowedDomains,
      maxConcurrency,
      maxRequestsPerSecond,
      protocolAuthorizationNote,
      secretRef: form.secretRef.trim() || undefined,
      signingSecret: form.signingSecret.trim() || undefined,
    })
    form.signingSecret = ''
    await load()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  } finally {
    saving.value = false
  }
}

function openPolicyEdit(p: ResourceQuotaSnapshot) {
  editingPolicy.value = p
  policyEditForm.maxConcurrency = p.targetConcurrency ?? p.maxConcurrency
  policyEditForm.maxRequestsPerSecond = p.maxRequestsPerSecond ?? ''
  policyEditForm.reason = 'Operator quota adjustment'
}

async function savePolicy() {
  const target = editingPolicy.value
  if (!target) return
  error.value = ''
  receipt.value = null
  saving.value = true
  try {
    const rps =
      policyEditForm.maxRequestsPerSecond === ''
        ? null
        : Number(policyEditForm.maxRequestsPerSecond)
    const res = await platformApi.patchResourcePolicyWithReceipt(target.scope, target.scopeId, {
      expectedRevision: target.policyRevision,
      maxConcurrency: Number(policyEditForm.maxConcurrency),
      maxRequestsPerSecond: rps !== null && Number.isFinite(rps) ? rps : null,
      reason: policyEditForm.reason,
    })
    receipt.value = res
    editingPolicy.value = null
    if (res.state !== 'pending_confirmation') {
      await load()
    }
  } catch (e) {
    const msg = (e as Error).message
    if (msg.toLowerCase().includes('conflict') || msg.includes('409') || msg.toLowerCase().includes('revision')) {
      error.value = `修订号冲突，策略已被其他操作者更新，已自动回读最新策略：${msg}`
      editingPolicy.value = null
      await load()
    } else if (!isAbortLikeError(e)) {
      error.value = msg
    }
  } finally {
    saving.value = false
  }
}

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], load)
onMounted(load)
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
          <h3 class="card-title" style="margin: 0">P08 · 数据源与多层级配额治理</h3>
          <p class="muted-note">
            覆盖度：
            <span class="badge" :class="coverage === 'complete' ? 'badge-ok' : 'badge-warn'">
              {{ formatCoverageLabel(coverage) }}
            </span>
            · 全局 / 租户 / 来源 / Spider 属于独立并发约束层级，<strong>禁止将不同层级上限相加展示为可用总量</strong>。
          </p>
        </div>
        <button type="button" class="btn" :disabled="loading" @click="load">刷新快照</button>
      </div>
    </div>

    <!-- Highcharts Grouped Bar Chart for Multi-Scope Quota -->
    <MetricChart
      chart-type="bar"
      title="各作用域独立配额对比（上限 / 已授权 / 在用 / 冻结）"
      aria-label="多层级配额分组条形图"
      :height="280"
      :state="loading ? 'loading' : policies.length > 0 ? undefined : snapshot ? 'empty' : 'samplingGap'"
      :state-message="snapshot ? undefined : '后端尚未提供 F03 /resources/snapshot 接口，无法读取实时授权与冻结计数。'"
      :options="quotaBarOptions"
      :sampling-info="snapshot ? `观测于 ${formatUtc(snapshot.asOfUtc)} · 点击条形联动 P09` : undefined"
    />

    <!-- Quota Policy Hierarchy Table -->
    <div v-if="policies.length > 0" class="card">
      <h3 class="card-title">配额作用域收敛与修订状态</h3>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>作用域</th>
              <th>当前持有 vs 目标上限</th>
              <th>在用 / 可用 / 冻结</th>
              <th>等待数</th>
              <th>RPS 上限</th>
              <th>状态</th>
              <th>修订号</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr
              v-for="p in policies"
              :key="`${p.scope}:${p.scopeId}`"
              :style="selectedScopeKey === `${p.scope}:${p.scopeId}` ? 'background: #eff6ff' : ''"
            >
              <td>
                <button type="button" class="link-btn" @click="selectedScopeKey = `${p.scope}:${p.scopeId}`">
                  <strong>{{ p.scope }}</strong>: <code>{{ p.scopeId }}</code>
                </button>
              </td>
              <td>
                <strong>当前 {{ p.currentGranted }}</strong> /
                <span>目标 {{ p.targetConcurrency ?? p.maxConcurrency }}</span>
                <span
                  v-if="p.isConverging || p.currentGranted > (p.targetConcurrency ?? p.maxConcurrency)"
                  class="badge badge-warn"
                  style="margin-left: 6px"
                >
                  缩容收敛中（未截断当前值）
                </span>
              </td>
              <td>{{ p.inUse }} / {{ p.available }} / {{ p.frozen }}</td>
              <td>{{ formatNumber(p.waitingCount) }}</td>
              <td>{{ p.maxRequestsPerSecond != null ? p.maxRequestsPerSecond : '-' }}</td>
              <td><span class="badge" :class="stateBadgeClass(p.enforcementState)">{{ p.enforcementState }}</span></td>
              <td>v{{ p.policyRevision }}</td>
              <td>
                <button v-if="canWrite" type="button" class="btn btn-sm" @click="openPolicyEdit(p)">
                  调整策略
                </button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Scope Contributors Breakdown -->
    <div v-if="selectedPolicy" class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <h4 class="sub-heading" style="margin: 0">
          作用域贡献明细：{{ selectedPolicy.scope }}:<code>{{ selectedPolicy.scopeId }}</code>
        </h4>
        <RouterLink class="btn btn-sm" :to="{ name: 'activity' }">前往采集活动 (P09)</RouterLink>
      </div>
      <div v-if="selectedPolicy.contributorsAvailable && selectedPolicy.contributors?.length" class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>类型</th>
              <th>对象 ID</th>
              <th>在用</th>
              <th>已授权</th>
              <th>跳转</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="c in selectedPolicy.contributors" :key="`${c.kind}-${c.id}`">
              <td>{{ c.kind }}</td>
              <td><code>{{ c.id }}</code></td>
              <td>{{ c.inUse }}</td>
              <td>{{ formatNumber(c.granted) }}</td>
              <td>
                <RouterLink
                  v-if="c.kind === 'Spider'"
                  class="link-btn"
                  :to="{ name: 'activity', query: { spiderId: c.id } }"
                >
                  P09 活动
                </RouterLink>
                <RouterLink
                  v-else-if="c.kind === 'Run'"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: c.id } }"
                >
                  P04 详情
                </RouterLink>
                <RouterLink
                  v-else-if="c.kind === 'Worker'"
                  class="link-btn"
                  :to="{ name: 'worker-detail', params: { workerId: c.id } }"
                >
                  P07 节点
                </RouterLink>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-else class="notice-banner notice-info">
        仅掌握作用域总量（当前在用 {{ selectedPolicy.inUse }} / 当前持有 {{ selectedPolicy.currentGranted }}）。
        {{ selectedPolicy.contributorsMissingReason || '当前 Host 未提供细粒度贡献占比，系统不会伪造比例。' }}
      </div>
    </div>

    <!-- DataSource Registration Form -->
    <div v-if="canWrite" class="card">
      <h3 class="card-title">注册授权数据源与密钥引用</h3>
      <div class="form-row">
        <input v-model="form.dataSourceId" placeholder="数据源 ID" />
        <input v-model="form.name" placeholder="数据源名称" />
        <input v-model="form.allowedDomainsText" placeholder="允许域名 (逗号分隔)" style="min-width: 220px" />
        <input v-model.number="form.maxConcurrency" type="number" placeholder="并发上限" style="width: 100px" />
        <input v-model.number="form.maxRequestsPerSecond" type="number" placeholder="RPS 上限" style="width: 100px" />
        <input v-model="form.protocolAuthorizationNote" placeholder="协议授权说明 (必填)" style="min-width: 220px" />
        <input v-model="form.secretRef" placeholder="密钥引用 (secretRef)" style="min-width: 200px" />
        <input v-model="form.signingSecret" type="password" placeholder="签名密钥 (可选，加密保存)" style="min-width: 200px" />
        <button type="button" class="btn btn-primary" :disabled="saving" @click="submitDataSource">
          保存并同步
        </button>
      </div>
    </div>

    <!-- Registered DataSources Table -->
    <div class="card">
      <h3 class="card-title">已登记授权数据源 (platform_datasource)</h3>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>ID</th>
              <th>租户</th>
              <th>名称</th>
              <th>允许域名</th>
              <th>并发 / RPS</th>
              <th>SecretRef</th>
              <th>Policy Rev</th>
              <th>授权说明</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="ds in items" :key="ds.dataSourceId">
              <td><code>{{ ds.dataSourceId }}</code></td>
              <td>{{ ds.tenantId }}</td>
              <td>{{ ds.name }}</td>
              <td>{{ ds.allowedDomains.join(', ') }}</td>
              <td>{{ ds.maxConcurrency }} / {{ ds.maxRequestsPerSecond }}</td>
              <td>
                <code>{{ ds.secretRef || '-' }}</code>
                <span class="badge" :class="ds.hasSigningSecret ? 'badge-ok' : 'badge-warn'" style="margin-left: 6px">
                  {{ ds.hasSigningSecret ? '已配置密钥' : '未配置密钥' }}
                </span>
              </td>
              <td>v{{ ds.policyRevision }}</td>
              <td>{{ ds.protocolAuthorizationNote }}</td>
            </tr>
            <tr v-if="!items.length">
              <td colspan="8" class="muted-inline">暂无数据源配置</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Policy Edit Modal -->
    <div v-if="editingPolicy" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="调整配额策略">
      <div class="modal-panel">
        <h3 class="card-title" style="margin: 0">
          调整配额策略：{{ editingPolicy.scope }}:<code>{{ editingPolicy.scopeId }}</code>
        </h3>
        <p class="muted-note">乐观锁修订号：v{{ editingPolicy.policyRevision }}（若并发修改将提示冲突并自动回读）。</p>
        <div class="form-grid">
          <div class="form-field">
            <label for="pol-conc">目标并发上限 (maxConcurrency)</label>
            <input id="pol-conc" v-model.number="policyEditForm.maxConcurrency" type="number" min="1" />
          </div>
          <div class="form-field">
            <label for="pol-rps">RPS 上限 (可选)</label>
            <input id="pol-rps" v-model="policyEditForm.maxRequestsPerSecond" type="number" min="0" step="0.1" />
          </div>
        </div>
        <div class="form-field">
          <label for="pol-reason">调整审计原因</label>
          <input id="pol-reason" v-model="policyEditForm.reason" />
        </div>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn" @click="editingPolicy = null">取消</button>
          <button type="button" class="btn btn-primary" :disabled="saving" @click="savePolicy">提交更新</button>
        </div>
      </div>
    </div>
  </div>
</template>
