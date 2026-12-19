<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import SideDrawer from '../components/SideDrawer.vue'
import MetricChart from '../components/charts/MetricChart.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type { AlertIncident, AlertRule, OperationAuditEntry } from '../types/platform'
import { formatUtc, stateBadgeClass } from '../utils/format'

const route = useRoute()
const workspace = useWorkspaceContext()

const rules = ref<AlertRule[]>([])
const incidents = ref<AlertIncident[]>([])
const audits = ref<OperationAuditEntry[]>([])
const statusFilter = ref(typeof route.query.status === 'string' ? route.query.status : '')
const loading = ref(false)
const error = ref('')
const notice = ref('')
const inspectingIncident = ref<AlertIncident | null>(null)

const ruleForm = reactive({
  ruleId: '',
  name: '',
  metricKind: 'DeadTaskCount',
  windowSeconds: 300,
  thresholdValue: 5,
  distinctTargetsOnly: true,
  denominatorMetric: '',
  spiderId: '',
  isEnabled: true,
})

const subForm = reactive({
  subscriptionId: '',
  destination: `${window.location.origin}/api/platform/v1/webhooks/maguire`,
  eventTypeFilter: '',
})

const canManage = computed(() => workspace.hasPermission('alerts:manage'))
const canAudit = computed(() => workspace.hasPermission('audit:read'))

const filteredIncidents = computed(() => {
  if (!statusFilter.value) return incidents.value
  return incidents.value.filter((inc) => {
    const effective = inc.status || (inc.acknowledged ? 'Acknowledged' : 'Open')
    return effective.toLowerCase() === statusFilter.value.toLowerCase()
  })
})

const alertDistributionOptions = computed<Options>(() => {
  const counts = new Map<string, number>()
  for (const inc of incidents.value) {
    const key = `${inc.severity || 'Warning'} · ${inc.eventKind || inc.ruleId}`
    counts.set(key, (counts.get(key) ?? 0) + (inc.occurrenceCount ?? 1))
  }
  const entries = Array.from(counts.entries()).sort((a, b) => b[1] - a[1]).slice(0, 12)
  return {
    xAxis: { categories: entries.map(([k]) => k) },
    yAxis: { title: { text: '累计出现次数' }, allowDecimals: false, min: 0 },
    series: [
      {
        type: 'bar',
        name: '告警分布',
        color: '#dc2626',
        data: entries.map(([k, v]) => ({
          y: v,
          custom: {
            detail: `${k} · 点击筛选告警中心`,
            drilldown: {
              targetRouteName: 'alerts',
              sourceCard: 'alert-distribution-bar',
              label: k,
            },
          },
        })),
      },
    ],
  }
})

function incidentTargetLink(inc: AlertIncident): { label: string; to: Record<string, unknown> } | null {
  const kind = (inc.targetKind ?? '').toLowerCase()
  const tid = inc.targetId ?? ''
  if (kind.includes('worker') || kind.includes('node')) {
    return tid
      ? { label: '查看节点 (P07)', to: { name: 'worker-detail', params: { workerId: tid } } }
      : { label: '查看集群 (P07)', to: { name: 'cluster' } }
  }
  if (kind.includes('plan')) {
    return tid
      ? { label: '查看计划 (P05)', to: { name: 'plan-detail', params: { planId: tid } } }
      : { label: '查看计划 (P05)', to: { name: 'plans' } }
  }
  if (kind.includes('package') || kind.includes('plugin')) {
    return { label: '查看包与版本 (P03)', to: { name: 'packages' } }
  }
  if (kind.includes('api') || kind.includes('client')) {
    return { label: '查看开放 API (P11)', to: { name: 'open-api' } }
  }
  if (kind.includes('delivery') || kind.includes('result') || kind.includes('asset')) {
    return { label: '查看结果与交付 (P10)', to: { name: 'results', query: inc.runId ? { runId: inc.runId } : {} } }
  }
  if (inc.runId || inc.taskId) {
    return { label: '查看失败任务 (P06)', to: { name: 'failures', query: { ...(inc.runId ? { runId: inc.runId } : {}), mode: 'history' } } }
  }
  return null
}

async function load() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const [rRes, iRes, aRes] = await Promise.all([
      platformApi.listAlertRules(),
      platformApi.listAlertIncidents({ status: statusFilter.value || undefined, limit: 200 }),
      canAudit.value ? platformApi.listAuditLogs(100) : Promise.resolve({ items: [] as OperationAuditEntry[] }),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    rules.value = rRes.items
    incidents.value = iRes.items
    audits.value = aRes.items
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function addRule() {
  if (!ruleForm.ruleId.trim() || !ruleForm.name.trim()) {
    error.value = '请填写 Rule ID 与规则名称'
    return
  }
  error.value = ''
  notice.value = ''
  try {
    await platformApi.createAlertRule({
      ruleId: ruleForm.ruleId.trim(),
      name: ruleForm.name.trim(),
      metricKind: ruleForm.metricKind,
      windowSeconds: Number(ruleForm.windowSeconds),
      thresholdValue: Number(ruleForm.thresholdValue),
      distinctTargetsOnly: ruleForm.distinctTargetsOnly,
      denominatorMetric: ruleForm.metricKind === 'FailureRatePercent' ? (ruleForm.denominatorMetric || 'total_attempts_in_window') : undefined,
      spiderId: ruleForm.spiderId.trim() || null,
      isEnabled: ruleForm.isEnabled,
    })
    ruleForm.ruleId = ''
    ruleForm.name = ''
    notice.value = '窗口告警规则已创建。'
    await load()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function ackIncident(incidentId: string) {
  error.value = ''
  try {
    await platformApi.ackAlertIncident(incidentId)
    notice.value = `告警 ${incidentId} 已确认。`
    await load()
  } catch (e) {
    if (isEndpointUnavailableError(e)) {
      error.value = '当前后端尚未提供 /alerts/incidents/{id}/ack 接口。'
    } else if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  }
}

async function resolveIncident(incidentId: string) {
  error.value = ''
  try {
    await platformApi.resolveAlertIncident(incidentId)
    notice.value = `告警 ${incidentId} 已标记恢复并保留历史记录。`
    await load()
  } catch (e) {
    if (isEndpointUnavailableError(e)) {
      error.value = '当前后端尚未提供 /alerts/incidents/{id}/resolve 接口。'
    } else if (!isAbortLikeError(e)) {
      error.value = (e as Error).message
    }
  }
}

async function addSubscription() {
  if (!subForm.subscriptionId.trim() || !subForm.destination.trim()) {
    error.value = '请填写 Subscription ID 与目标 URL'
    return
  }
  error.value = ''
  try {
    await platformApi.registerSubscription({
      subscriptionId: subForm.subscriptionId.trim(),
      destination: subForm.destination.trim(),
      eventTypeFilter: subForm.eventTypeFilter.trim() || undefined,
    })
    subForm.subscriptionId = ''
    notice.value = 'Webhook 订阅已提交注册。'
    await load()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], load)
onMounted(load)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>
    <div v-if="notice" class="notice-banner notice-info">{{ notice }}</div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P12 · 窗口告警、脱敏日志与操作审计</h3>
          <p class="muted-note">
            严格区分：失败尝试、最终失败、运行事件、操作审计与聚合告警。按事件 ID/序号去重，按运行域+租户+规则+对象归并。
          </p>
        </div>
        <button type="button" class="btn" :disabled="loading" @click="load">刷新</button>
      </div>
    </div>

    <MetricChart
      chart-type="bar"
      title="告警严重度与类型分布"
      aria-label="告警分布条形图"
      :height="240"
      :state="loading ? 'loading' : incidents.length > 0 ? undefined : 'empty'"
      :options="alertDistributionOptions"
      :sampling-info="`基于去重归并后的实际告警事件`"
    />

    <!-- Alert Rules -->
    <div class="card" style="display: flex; flex-direction: column; gap: 12px">
      <h3 class="card-title" style="margin: 0">窗口化告警规则</h3>
      <div v-if="canManage" class="card-subtle">
        <div class="form-grid">
          <div class="form-field">
            <label for="ar-id">Rule ID</label>
            <input id="ar-id" v-model="ruleForm.ruleId" placeholder="rule-dead-5-in-5m" />
          </div>
          <div class="form-field">
            <label for="ar-name">规则名称</label>
            <input id="ar-name" v-model="ruleForm.name" placeholder="5分钟内5个不同任务进入Dead" />
          </div>
          <div class="form-field">
            <label for="ar-kind">指标类型</label>
            <select id="ar-kind" v-model="ruleForm.metricKind">
              <option value="DeadTaskCount">DeadTaskCount (最终失败任务数)</option>
              <option value="FailureCount">FailureCount (失败事件数)</option>
              <option value="FailureRatePercent">FailureRatePercent (失败率%)</option>
              <option value="WorkerOffline">WorkerOffline (节点离线)</option>
              <option value="PlanSkipped">PlanSkipped (计划异常)</option>
              <option value="PluginLoadFailed">PluginLoadFailed (插件失败)</option>
              <option v-if="workspace.ecommerceEnabled.value" value="PriceDropPercent">PriceDropPercent (电商示例)</option>
            </select>
          </div>
          <div class="form-field">
            <label for="ar-win">时间窗口 (秒)</label>
            <input id="ar-win" v-model.number="ruleForm.windowSeconds" type="number" min="10" />
          </div>
          <div class="form-field">
            <label for="ar-th">阈值</label>
            <input id="ar-th" v-model.number="ruleForm.thresholdValue" type="number" min="0" step="0.1" />
          </div>
          <div class="form-field">
            <label for="ar-sp">限定 Spider ID (可选)</label>
            <input id="ar-sp" v-model="ruleForm.spiderId" placeholder="留空表示全部" />
          </div>
        </div>
        <div v-if="ruleForm.metricKind === 'FailureRatePercent'" class="notice-banner notice-warn" style="margin-top: 8px">
          失败率规则必须明确分母与采样窗口（当前窗口 {{ ruleForm.windowSeconds }} 秒）；分母为 0 或无样本时不得视作正常。
        </div>
        <div class="split-row" style="margin-top: 10px">
          <div class="form-row">
            <label class="stat-inline">
              <input v-model="ruleForm.distinctTargetsOnly" type="checkbox" />
              仅按不同对象去重计数（防止重复通知误触发）
            </label>
            <label class="stat-inline">
              <input v-model="ruleForm.isEnabled" type="checkbox" />
              启用规则
            </label>
          </div>
          <button type="button" class="btn btn-primary btn-sm" @click="addRule">创建告警规则</button>
        </div>
      </div>

      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Rule ID</th>
              <th>名称</th>
              <th>指标类型</th>
              <th>窗口 / 去重</th>
              <th>阈值</th>
              <th>Spider</th>
              <th>状态</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="r in rules" :key="r.ruleId">
              <td><code>{{ r.ruleId }}</code></td>
              <td>{{ r.name }}</td>
              <td><code>{{ r.metricKind }}</code></td>
              <td>
                {{ r.windowSeconds ? `${r.windowSeconds}s` : '瞬时/未配置' }}
                <span v-if="r.distinctTargetsOnly" class="badge badge-info" style="margin-left: 4px">去重对象</span>
              </td>
              <td>{{ r.thresholdValue }}</td>
              <td>{{ r.spiderId || '*' }}</td>
              <td><span class="badge" :class="r.isEnabled ? 'badge-ok' : 'badge-neutral'">{{ r.isEnabled ? '启用' : '停用' }}</span></td>
            </tr>
            <tr v-if="!rules.length">
              <td colspan="7" class="muted-inline">暂无告警规则</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Deduplicated Incidents -->
    <div class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">归并告警事件（支持确认 / 恢复生命周期）</h3>
        <select v-model="statusFilter" @change="load">
          <option value="">全部状态</option>
          <option value="Open">Open (未处理)</option>
          <option value="Acknowledged">Acknowledged (已确认)</option>
          <option value="Resolved">Resolved (已恢复)</option>
        </select>
      </div>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>状态 / 严重度</th>
              <th>规则 / 说明</th>
              <th>出现次数</th>
              <th>首次 / 最近 (UTC)</th>
              <th>确认人</th>
              <th>关联排障</th>
              <th>操作</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="inc in filteredIncidents" :key="inc.incidentId">
              <td>
                <span class="badge" :class="stateBadgeClass(inc.status || (inc.acknowledged ? 'Acknowledged' : 'Open'))">
                  {{ inc.status || (inc.acknowledged ? 'Acknowledged' : 'Open') }}
                </span>
                <span class="badge" :class="stateBadgeClass(inc.severity)" style="margin-left: 4px">
                  {{ inc.severity }}
                </span>
              </td>
              <td>
                <div><code>{{ inc.ruleId }}</code></div>
                <div class="muted-inline">{{ inc.message }}</div>
              </td>
              <td>{{ inc.occurrenceCount ?? 1 }}</td>
              <td>
                <div>首：{{ formatUtc(inc.firstSeenAtUtc ?? inc.createdAtUtc) }}</div>
                <div class="muted-inline">近：{{ formatUtc(inc.lastSeenAtUtc ?? inc.createdAtUtc) }}</div>
              </td>
              <td>{{ inc.acknowledgedBy || '-' }}</td>
              <td>
                <RouterLink v-if="incidentTargetLink(inc)" class="link-btn" :to="incidentTargetLink(inc)!.to">
                  {{ incidentTargetLink(inc)!.label }}
                </RouterLink>
                <span v-else class="muted-inline">-</span>
              </td>
              <td>
                <div class="cell-actions">
                  <button type="button" class="btn btn-sm" @click="inspectingIncident = inc">脱敏详情</button>
                  <button
                    v-if="canManage && (inc.status ?? (inc.acknowledged ? 'Acknowledged' : 'Open')) === 'Open'"
                    type="button"
                    class="btn btn-sm"
                    @click="ackIncident(inc.incidentId)"
                  >
                    确认
                  </button>
                  <button
                    v-if="canManage && inc.status !== 'Resolved'"
                    type="button"
                    class="btn btn-sm btn-primary"
                    @click="resolveIncident(inc.incidentId)"
                  >
                    恢复关闭
                  </button>
                </div>
              </td>
            </tr>
            <tr v-if="!filteredIncidents.length">
              <td colspan="7" class="muted-inline">暂无告警事件</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Webhook Subscription Manager -->
    <div v-if="canManage" class="card">
      <h3 class="card-title">Runtime Webhook 订阅管理</h3>
      <div class="form-row">
        <input v-model="subForm.subscriptionId" placeholder="Subscription ID" />
        <input v-model="subForm.destination" placeholder="Webhook 目标 URL" style="min-width: 340px" />
        <input v-model="subForm.eventTypeFilter" placeholder="事件过滤（留空订阅通用事件）" style="min-width: 220px" />
        <button type="button" class="btn btn-primary btn-sm" @click="addSubscription">注册订阅</button>
      </div>
    </div>

    <!-- Operation Audit Logs -->
    <div v-if="canAudit" class="card">
      <h3 class="card-title">操作审计日志 (platform_audit_log)</h3>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>时间 (UTC)</th>
              <th>操作者</th>
              <th>租户</th>
              <th>动作</th>
              <th>资源</th>
              <th>结果</th>
              <th>详情</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="a in audits" :key="a.auditId">
              <td>{{ formatUtc(a.occurredAtUtc) }}</td>
              <td>{{ a.actorUsername }}</td>
              <td>{{ a.tenantId }}</td>
              <td><code>{{ a.action }}</code></td>
              <td>{{ a.resourceType }}/{{ a.resourceId }}</td>
              <td><span class="badge" :class="a.succeeded ? 'badge-ok' : 'badge-err'">{{ a.succeeded ? '成功' : '失败' }}</span></td>
              <td style="max-width: 300px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap">
                <code>{{ a.detailJson }}</code>
              </td>
            </tr>
            <tr v-if="!audits.length">
              <td colspan="7" class="muted-inline">暂无审计日志</td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>

    <!-- Sanitized Attempt Error / Log Viewer Drawer -->
    <SideDrawer
      :open="Boolean(inspectingIncident)"
      :title="`告警脱敏证据：${inspectingIncident?.incidentId ?? ''}`"
      subtitle="未接入外部集中日志服务时仅展示已持久化的 Attempt 错误与脱敏摘要"
      @close="inspectingIncident = null"
    >
      <template v-if="inspectingIncident">
        <div class="notice-banner notice-info">
          日志覆盖说明：当前平台仅展示持久化 Attempt 错误摘要与脱敏事件内容；如需完整控制台日志，请在 Host 侧接入集中日志后端。
        </div>
        <div><strong>规则 ID：</strong><code>{{ inspectingIncident.ruleId }}</code></div>
        <div><strong>错误分类：</strong>{{ inspectingIncident.errorCategory || '未知' }}</div>
        <div><strong>消息摘要：</strong>{{ inspectingIncident.message }}</div>
        <div><strong>恢复时间：</strong>{{ formatUtc(inspectingIncident.resolvedAtUtc) }}</div>
        <pre v-if="inspectingIncident.sanitizedLogExcerpt" class="mono-box">{{ inspectingIncident.sanitizedLogExcerpt }}</pre>
        <div v-else class="muted-note">无附加脱敏日志片段。</div>
      </template>
    </SideDrawer>
  </div>
</template>
