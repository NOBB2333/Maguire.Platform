<script setup lang="ts">
import type { Options } from 'highcharts'
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import MetricChart from '../components/charts/MetricChart.vue'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  ApiApplicationRecord,
  ApiCallLogEntry,
  ApiCallSummaryResponse,
  ApiClientRecord,
  ApiGrantRecord,
  ApiKeyRecord,
  CreatedApiKeyResult,
  DrilldownPayload,
  OpenApiEndpointDescriptor,
} from '../types/platform'
import { formatNumber, formatUtc, safeExternalCustomerDocsPath, stateBadgeClass } from '../utils/format'

const props = defineProps<{ appId?: string }>()
const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()

const activeAppId = computed(
  () => props.appId ?? (typeof route.params.appId === 'string' ? route.params.appId : ''),
)

const activeTab = ref<'apps' | 'clients' | 'endpoints' | 'calls'>('apps')
const loading = ref(false)
const error = ref('')
const notice = ref('')
const unavailable = ref(false)

const endpoints = ref<OpenApiEndpointDescriptor[]>([])
const clients = ref<ApiClientRecord[]>([])
const apps = ref<ApiApplicationRecord[]>([])

// App detail state
const selectedApp = ref<ApiApplicationRecord | null>(null)
const keys = ref<ApiKeyRecord[]>([])
const grants = ref<ApiGrantRecord[]>([])
const oneTimeKeyModal = ref<CreatedApiKeyResult | null>(null)

// Call logs & analytics
const callSummary = ref<ApiCallSummaryResponse | null>(null)
const calls = ref<ApiCallLogEntry[]>([])
const callsCursor = ref<string | null>(null)
const callsHasMore = ref(false)
const callFilters = reactive({
  clientId: '',
  appId: activeAppId.value,
  endpointId: '',
  httpStatus: '',
  fromUtc: '',
  toUtc: '',
})

// Forms
const clientForm = reactive({
  name: '',
  contactEmail: '',
  notes: '',
})
const appForm = reactive({
  clientId: '',
  name: '',
  description: '',
})
const keyForm = reactive({
  label: '',
  expiresAtUtc: '',
})

const canViewRuns = computed(() => workspace.hasPermission('runs:read'))

async function loadOverview() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  unavailable.value = false
  try {
    const [epRes, cRes, aRes] = await Promise.all([
      platformApi.listOpenApiEndpoints(),
      platformApi.listApiClients(),
      platformApi.listApiApps(),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    endpoints.value = epRes.items
    clients.value = cRes.items
    apps.value = aRes.items
    if (!appForm.clientId && clients.value.length > 0) {
      appForm.clientId = clients.value[0].clientId
    }
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (isEndpointUnavailableError(e)) {
      unavailable.value = true
    } else {
      error.value = (e as Error).message
    }
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadAppDetail(appId: string) {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const [app, kRes, gRes, epRes] = await Promise.all([
      platformApi.getApiApp(appId),
      platformApi.listApiKeys(appId),
      platformApi.getApiAppGrants(appId),
      endpoints.value.length ? Promise.resolve({ items: endpoints.value }) : platformApi.listOpenApiEndpoints(),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    selectedApp.value = app
    keys.value = kRes.items
    endpoints.value = epRes.items
    // Merge existing grants with code-registered endpoints catalog
    const byId = new Map(gRes.items.map((g) => [g.endpointId, g]))
    grants.value = epRes.items.map((ep) => {
      const existing = byId.get(ep.endpointId)
      return existing
        ? {
            ...existing,
            billOnFailure: Boolean(existing.billOnFailure),
            allowedTenants: existing.allowedTenants ? [...existing.allowedTenants] : [app.tenantId],
          }
        : {
            endpointId: ep.endpointId,
            version: ep.version,
            enabled: false,
            rateLimitPerMinute: 60,
            dailyQuota: ep.defaultDailyQuota ?? 1000,
            monthlyQuota: ep.defaultMonthlyQuota ?? 30000,
            allowedTenants: [app.tenantId],
            timeZoneId: 'UTC',
            billOnFailure: false,
          }
    })
    callFilters.appId = appId
    await loadCallsAnalytics()
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    error.value = (e as Error).message
  } finally {
    if (workspace.isCurrentEpoch(epoch)) {
      loading.value = false
    }
  }
}

async function loadCallsAnalytics(cursor?: string) {
  const epoch = workspace.contextEpoch.value
  try {
    const params = {
      clientId: callFilters.clientId || undefined,
      appId: callFilters.appId || undefined,
      endpointId: callFilters.endpointId || undefined,
      fromUtc: callFilters.fromUtc || workspace.timeRange.value.fromUtc,
      toUtc: callFilters.toUtc || workspace.timeRange.value.toUtc,
    }
    const [sumRes, logRes] = await Promise.all([
      platformApi.getApiCallsSummary(params),
      platformApi.listApiCalls({
        ...params,
        httpStatus: callFilters.httpStatus ? Number(callFilters.httpStatus) : undefined,
        cursor,
        limit: 50,
      }),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    callSummary.value = sumRes
    calls.value = cursor ? [...calls.value, ...logRes.items] : logRes.items
    callsCursor.value = logRes.nextCursor ?? null
    callsHasMore.value = Boolean(logRes.hasMore && logRes.nextCursor)
  } catch (e) {
    if (!workspace.isCurrentEpoch(epoch) || isAbortLikeError(e)) return
    if (!isEndpointUnavailableError(e)) error.value = (e as Error).message
  }
}

async function createClient() {
  if (!clientForm.name.trim()) {
    error.value = '请填写客户名称'
    return
  }
  error.value = ''
  try {
    await platformApi.createApiClient({
      name: clientForm.name.trim(),
      contactEmail: clientForm.contactEmail.trim() || undefined,
      tenantId: workspace.tenantId.value || undefined,
      notes: clientForm.notes.trim() || undefined,
    })
    clientForm.name = ''
    clientForm.contactEmail = ''
    clientForm.notes = ''
    notice.value = '客户已创建。'
    await loadOverview()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function createApp() {
  if (!appForm.clientId || !appForm.name.trim()) {
    error.value = '请选择客户并填写应用名称'
    return
  }
  error.value = ''
  try {
    const created = await platformApi.createApiApp({
      clientId: appForm.clientId,
      name: appForm.name.trim(),
      description: appForm.description.trim() || undefined,
      tenantId: workspace.tenantId.value || undefined,
    })
    appForm.name = ''
    appForm.description = ''
    notice.value = `应用 ${created.name} 已创建。`
    await loadOverview()
    void router.push({ name: 'open-api-app-detail', params: { appId: created.appId } })
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function issueKey() {
  if (!activeAppId.value || !keyForm.label.trim()) {
    error.value = '请输入 Key 标签'
    return
  }
  error.value = ''
  try {
    const res = await platformApi.createApiKey(activeAppId.value, {
      label: keyForm.label.trim(),
      expiresAtUtc: keyForm.expiresAtUtc.trim() || undefined,
    })
    keyForm.label = ''
    keyForm.expiresAtUtc = ''
    oneTimeKeyModal.value = res
    await loadAppDetail(activeAppId.value)
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function revokeKey(keyId: string) {
  if (!activeAppId.value) return
  error.value = ''
  try {
    await platformApi.revokeApiKey(activeAppId.value, keyId)
    notice.value = `密钥 ${keyId} 已撤销，新请求将被拒绝 (401/403)。`
    await loadAppDetail(activeAppId.value)
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

function formatAllowedTenants(tenants?: string[]): string {
  return (tenants ?? []).join(', ')
}

function updateAllowedTenants(grant: ApiGrantRecord, rawValue: string) {
  grant.allowedTenants = rawValue
    .split(/[,，\s]+/)
    .map((s) => s.trim())
    .filter(Boolean)
}

async function saveGrants() {
  if (!activeAppId.value) return
  error.value = ''
  notice.value = ''
  try {
    await platformApi.putApiAppGrants(activeAppId.value, grants.value)
    notice.value = '接口授权与周期硬额度已保存。'
    await loadAppDetail(activeAppId.value)
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function copySecretOnce(secret: string) {
  try {
    await navigator.clipboard.writeText(secret)
    notice.value = '已复制一次性密钥到剪贴板，请立即妥善保存。'
  } catch {
    notice.value = '请手动选中上方密钥复制保存。'
  }
}

const callVolumeOptions = computed<Options>(() => {
  const buckets = callSummary.value?.buckets ?? []
  const toDrill = (bucketUtc: string, statusCode: string, label: string) => {
    const startMs = Date.parse(bucketUtc)
    const endIso = new Date(startMs + 60_000).toISOString()
    return {
      targetRouteName: 'open-api' as const,
      query: {
        httpStatus: statusCode,
        ...(callFilters.appId ? { appId: callFilters.appId } : {}),
        ...(callFilters.endpointId ? { endpointId: callFilters.endpointId } : {}),
      },
      fromUtc: bucketUtc,
      toUtc: endIso,
      sourceCard: 'openapi-call-volume',
      label,
    }
  }
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: '调用次数' }, allowDecimals: false },
    plotOptions: { column: { stacking: 'normal' } },
    series: [
      {
        type: 'column',
        name: '2xx 完成',
        color: '#16a34a',
        data: buckets.map((b) => ({
          x: Date.parse(b.bucketUtc),
          y: b.status2xx,
          custom: { detail: '2xx 完成响应', drilldown: toDrill(b.bucketUtc, '200', `${formatUtc(b.bucketUtc)} 2xx`) },
        })),
      },
      {
        type: 'column',
        name: '202 异步受理',
        color: '#2563eb',
        data: buckets.map((b) => ({
          x: Date.parse(b.bucketUtc),
          y: b.status202,
          custom: { detail: '202 Accepted（与完成分列）', drilldown: toDrill(b.bucketUtc, '202', `${formatUtc(b.bucketUtc)} 202`) },
        })),
      },
      {
        type: 'column',
        name: '429 限流/额度耗尽',
        color: '#d97706',
        data: buckets.map((b) => ({
          x: Date.parse(b.bucketUtc),
          y: b.status429,
          custom: { detail: '429 配额耗尽或限流', drilldown: toDrill(b.bucketUtc, '429', `${formatUtc(b.bucketUtc)} 429`) },
        })),
      },
      {
        type: 'column',
        name: '4xx / 5xx 异常',
        color: '#dc2626',
        data: buckets.map((b) => ({
          x: Date.parse(b.bucketUtc),
          y: b.status4xx + b.status5xx,
          custom: { detail: '4xx / 5xx 错误', drilldown: toDrill(b.bucketUtc, '500', `${formatUtc(b.bucketUtc)} 异常`) },
        })),
      },
    ],
  }
})

const callLatencyOptions = computed<Options>(() => {
  const buckets = callSummary.value?.buckets ?? []
  return {
    xAxis: { type: 'datetime' },
    yAxis: { title: { text: '延迟 (ms)' }, min: 0 },
    series: [
      {
        type: 'line',
        name: '平均延迟 (ms)',
        color: '#0284c7',
        data: buckets.map((b) => [Date.parse(b.bucketUtc), b.avgLatencyMs ?? null]),
      },
      {
        type: 'line',
        name: 'P95 延迟 (ms)',
        color: '#7c3aed',
        data: buckets.map((b) => [Date.parse(b.bucketUtc), b.p95LatencyMs ?? null]),
      },
    ],
  }
})

function onCallChartClick(payload: DrilldownPayload) {
  activeTab.value = 'calls'
  callFilters.httpStatus = payload.query?.httpStatus ?? ''
  callFilters.fromUtc = payload.fromUtc ?? ''
  callFilters.toUtc = payload.toUtc ?? ''
  void loadCallsAnalytics()
}

watch(activeAppId, (next) => {
  if (next) {
    void loadAppDetail(next)
  } else {
    selectedApp.value = null
    callFilters.appId = ''
  }
})

watch(
  () => [workspace.contextEpoch.value, workspace.refreshTick.value],
  ([nextEpoch], [prevEpoch]) => {
    if (nextEpoch !== prevEpoch) {
      callSummary.value = null
      calls.value = []
      callsCursor.value = null
      callsHasMore.value = false
    }
    void loadOverview()
    if (activeAppId.value) {
      void loadAppDetail(activeAppId.value)
    } else {
      void loadCallsAnalytics()
    }
  },
)

onMounted(async () => {
  await loadOverview()
  if (activeAppId.value) {
    await loadAppDetail(activeAppId.value)
  } else {
    await loadCallsAnalytics()
  }
})
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>
    <div v-if="notice" class="notice-banner notice-info">{{ notice }}</div>
    <div v-if="unavailable" class="notice-banner notice-warn">
      当前后端尚未启用 P11 开放 API 管理路由（<code>/clients</code>、<code>/apps</code>、<code>/calls</code>）。
    </div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">
            P11 · 客户与开放 API 管理
            <span v-if="selectedApp" class="badge badge-info" style="margin-left: 8px">{{ selectedApp.name }}</span>
          </h3>
          <p class="muted-note">
            外部客户密钥与后台账号、Framework 凭据严格隔离。客户路由独立使用 <code>/api/data/v1/*</code>，管理 API 不会出现在客户文档内。
          </p>
        </div>
        <div class="form-row">
          <a
            class="btn btn-sm"
            :href="safeExternalCustomerDocsPath(activeAppId || null)"
            target="_blank"
            rel="noopener noreferrer"
          >
            客户 Scalar API 文档（不含密钥）
          </a>
          <RouterLink v-if="activeAppId" class="btn btn-sm" :to="{ name: 'open-api' }">返回列表</RouterLink>
        </div>
      </div>
    </div>

    <!-- App Detail View -->
    <template v-if="activeAppId">
      <div class="card" style="display: flex; flex-direction: column; gap: 12px">
        <div class="split-row">
          <h3 class="card-title" style="margin: 0">API 密钥管理（新建后仅显示一次明文）</h3>
          <div class="form-row">
            <input v-model="keyForm.label" placeholder="Key 标签（如 production-sync）" />
            <input v-model="keyForm.expiresAtUtc" placeholder="过期 UTC (可选)" style="width: 190px" />
            <button type="button" class="btn btn-primary btn-sm" @click="issueKey">签发新 Key</button>
          </div>
        </div>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Key ID</th>
                <th>标签</th>
                <th>公开前缀</th>
                <th>状态</th>
                <th>最近使用</th>
                <th>操作</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="k in keys" :key="k.keyId">
                <td><code>{{ k.keyId }}</code></td>
                <td>{{ k.label }}</td>
                <td><code>{{ k.keyPrefix }}</code></td>
                <td><span class="badge" :class="stateBadgeClass(k.status)">{{ k.status }}</span></td>
                <td>{{ formatUtc(k.lastUsedAtUtc) }}</td>
                <td>
                  <button
                    type="button"
                    class="btn btn-sm btn-danger"
                    :disabled="k.status === 'Revoked'"
                    @click="revokeKey(k.keyId)"
                  >
                    立即撤销
                  </button>
                </td>
              </tr>
              <tr v-if="!keys.length">
                <td colspan="6" class="muted-inline">暂无 API Key</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>

      <div class="card" style="display: flex; flex-direction: column; gap: 12px">
        <div class="split-row">
          <h3 class="card-title" style="margin: 0">业务接口授权与限流/日/月硬额度（来自代码注册目录）</h3>
          <button type="button" class="btn btn-primary btn-sm" @click="saveGrants">保存授权策略</button>
        </div>
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>启用</th>
                <th>Endpoint ID</th>
                <th>版本</th>
                <th>每分钟限流</th>
                <th>日硬额度</th>
                <th>月硬额度</th>
                <th>失败扣费</th>
                <th>允许租户 (逗号分隔)</th>
                <th>时区</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="g in grants" :key="g.endpointId">
                <td><input v-model="g.enabled" type="checkbox" /></td>
                <td><code>{{ g.endpointId }}</code></td>
                <td>v{{ g.version }}</td>
                <td><input v-model.number="g.rateLimitPerMinute" type="number" min="0" style="width: 90px" /></td>
                <td><input v-model.number="g.dailyQuota" type="number" min="0" style="width: 100px" /></td>
                <td><input v-model.number="g.monthlyQuota" type="number" min="0" style="width: 110px" /></td>
                <td><input v-model="g.billOnFailure" type="checkbox" /></td>
                <td>
                  <input
                    :value="formatAllowedTenants(g.allowedTenants)"
                    placeholder="如 default"
                    style="width: 150px"
                    @input="updateAllowedTenants(g, ($event.target as HTMLInputElement).value)"
                  />
                </td>
                <td><input v-model="g.timeZoneId" style="width: 110px" /></td>
              </tr>
              <tr v-if="!grants.length">
                <td colspan="9" class="muted-inline">暂无已注册业务开放接口</td>
              </tr>
            </tbody>
          </table>
        </div>
      </div>
    </template>

    <!-- List Tabs when not inside a specific app -->
    <template v-else>
      <div class="card">
        <div class="tabs-bar">
          <button type="button" class="tab-btn" :class="{ active: activeTab === 'apps' }" @click="activeTab = 'apps'">
            客户应用 ({{ apps.length }})
          </button>
          <button type="button" class="tab-btn" :class="{ active: activeTab === 'clients' }" @click="activeTab = 'clients'">
            客户档案 ({{ clients.length }})
          </button>
          <button type="button" class="tab-btn" :class="{ active: activeTab === 'endpoints' }" @click="activeTab = 'endpoints'">
            接口目录 ({{ endpoints.length }})
          </button>
          <button type="button" class="tab-btn" :class="{ active: activeTab === 'calls' }" @click="activeTab = 'calls'; loadCallsAnalytics()">
            调用日志
          </button>
        </div>

        <template v-if="activeTab === 'apps'">
          <div class="form-row" style="margin-bottom: 12px">
            <select v-model="appForm.clientId">
              <option value="">选择归属客户</option>
              <option v-for="c in clients" :key="c.clientId" :value="c.clientId">{{ c.name }}</option>
            </select>
            <input v-model="appForm.name" placeholder="应用名称" />
            <input v-model="appForm.description" placeholder="说明（可选）" style="min-width: 220px" />
            <button type="button" class="btn btn-primary btn-sm" @click="createApp">创建应用</button>
          </div>
          <div class="table-scroll">
            <table class="data-table">
              <thead>
                <tr>
                  <th>App ID</th>
                  <th>名称</th>
                  <th>客户 ID</th>
                  <th>活跃 Key</th>
                  <th>授权接口</th>
                  <th>操作</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="a in apps" :key="a.appId">
                  <td><code>{{ a.appId }}</code></td>
                  <td>{{ a.name }}</td>
                  <td><code>{{ a.clientId }}</code></td>
                  <td>{{ formatNumber(a.activeKeyCount) }}</td>
                  <td>{{ formatNumber(a.grantCount) }}</td>
                  <td>
                    <RouterLink class="btn btn-sm btn-primary" :to="{ name: 'open-api-app-detail', params: { appId: a.appId } }">
                      管理 Key 与授权
                    </RouterLink>
                  </td>
                </tr>
                <tr v-if="!apps.length">
                  <td colspan="6" class="muted-inline">暂无客户应用</td>
                </tr>
              </tbody>
            </table>
          </div>
        </template>

        <template v-else-if="activeTab === 'clients'">
          <div class="form-row" style="margin-bottom: 12px">
            <input v-model="clientForm.name" placeholder="客户名称" />
            <input v-model="clientForm.contactEmail" placeholder="联系邮箱（可选）" />
            <input v-model="clientForm.notes" placeholder="备注" style="min-width: 220px" />
            <button type="button" class="btn btn-primary btn-sm" @click="createClient">新增客户</button>
          </div>
          <div class="table-scroll">
            <table class="data-table">
              <thead>
                <tr>
                  <th>Client ID</th>
                  <th>名称</th>
                  <th>邮箱</th>
                  <th>状态</th>
                  <th>创建时间</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="c in clients" :key="c.clientId">
                  <td><code>{{ c.clientId }}</code></td>
                  <td>{{ c.name }}</td>
                  <td>{{ c.contactEmail || '-' }}</td>
                  <td><span class="badge" :class="c.isActive ? 'badge-ok' : 'badge-warn'">{{ c.isActive ? '正常' : '停用' }}</span></td>
                  <td>{{ formatUtc(c.createdAtUtc) }}</td>
                </tr>
                <tr v-if="!clients.length">
                  <td colspan="5" class="muted-inline">暂无客户记录</td>
                </tr>
              </tbody>
            </table>
          </div>
        </template>

        <template v-else-if="activeTab === 'endpoints'">
          <div class="table-scroll">
            <table class="data-table">
              <thead>
                <tr>
                  <th>Endpoint ID</th>
                  <th>模式</th>
                  <th>路由</th>
                  <th>摘要</th>
                  <th>默认日/月额度</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="ep in endpoints" :key="ep.endpointId">
                  <td><code>{{ ep.endpointId }}</code> (v{{ ep.version }})</td>
                  <td><span class="badge badge-info">{{ ep.mode }}</span></td>
                  <td><code>{{ ep.httpMethod }} {{ ep.routeTemplate }}</code></td>
                  <td>{{ ep.summary }}</td>
                  <td>{{ formatNumber(ep.defaultDailyQuota) }} / {{ formatNumber(ep.defaultMonthlyQuota) }}</td>
                </tr>
                <tr v-if="!endpoints.length">
                  <td colspan="5" class="muted-inline">暂无已注册业务开放接口</td>
                </tr>
              </tbody>
            </table>
          </div>
        </template>
      </div>
    </template>

    <!-- Call Analytics Charts (always visible for overview or selected app) -->
    <div v-if="callSummary" class="kpi-grid">
      <div class="kpi-card">
        <div class="kpi-label">总调用次数</div>
        <div class="kpi-value">{{ formatNumber(callSummary.totalCalls) }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">202 异步受理</div>
        <div class="kpi-value" style="color: #2563eb">{{ formatNumber(callSummary.accepted202Count) }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">最终完成</div>
        <div class="kpi-value" style="color: #16a34a">{{ formatNumber(callSummary.completedCount) }}</div>
      </div>
      <div class="kpi-card">
        <div class="kpi-label">429 限流 / 4xx / 5xx</div>
        <div class="kpi-value" style="color: #dc2626">
          {{ callSummary.rateLimited429Count }} / {{ callSummary.error4xxCount }} / {{ callSummary.error5xxCount }}
        </div>
      </div>
    </div>

    <div class="chart-grid-2">
      <MetricChart
        chart-type="column"
        title="API 调用趋势与状态码分布（202 受理与完成分列）"
        aria-label="API 调用状态码柱状图"
        :height="260"
        :auto-navigate="false"
        :state="callSummary?.buckets?.length ? undefined : 'empty'"
        :options="callVolumeOptions"
        @drilldown="onCallChartClick"
      />
      <MetricChart
        chart-type="line"
        title="API 延迟趋势 (ms)"
        aria-label="API 延迟折线图"
        :height="260"
        :state="callSummary?.buckets?.length ? undefined : 'empty'"
        :options="callLatencyOptions"
      />
    </div>

    <!-- Call Logs Table -->
    <div class="card">
      <div class="split-row" style="margin-bottom: 10px">
        <h3 class="card-title" style="margin: 0">调用明细日志（存量查询无 Run 不显示空链接）</h3>
        <div class="form-row">
          <input v-model="callFilters.endpointId" placeholder="Endpoint ID" style="width: 150px" />
          <input v-model="callFilters.httpStatus" placeholder="HTTP 状态码" style="width: 100px" />
          <button type="button" class="btn btn-sm" @click="callFilters.fromUtc = ''; callFilters.toUtc = ''; loadCallsAnalytics()">筛选日志</button>
          <button v-if="callFilters.fromUtc || callFilters.httpStatus" type="button" class="btn btn-sm" @click="callFilters.httpStatus = ''; callFilters.fromUtc = ''; callFilters.toUtc = ''; loadCallsAnalytics()">清除条件</button>
        </div>
      </div>
      <div class="table-scroll">
        <table class="data-table">
          <thead>
            <tr>
              <th>Request ID</th>
              <th>App / Endpoint</th>
              <th>状态码 / 业务状态</th>
              <th>耗时</th>
              <th>关联 Run</th>
              <th>时间 (UTC)</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="log in calls" :key="log.requestId">
              <td><code>{{ log.requestId }}</code></td>
              <td>
                <code>{{ log.appId }}</code>
                <div class="muted-inline"><code>{{ log.endpointId }}</code></div>
              </td>
              <td>
                <span class="badge" :class="log.httpStatus >= 400 ? 'badge-err' : log.httpStatus === 202 ? 'badge-info' : 'badge-ok'">
                  {{ log.httpStatus }}
                </span>
                <span v-if="log.businessStatus" class="muted-inline" style="margin-left: 6px">{{ log.businessStatus }}</span>
              </td>
              <td>{{ log.durationMs }} ms</td>
              <td>
                <RouterLink
                  v-if="log.runId && canViewRuns"
                  class="link-btn"
                  :to="{ name: 'run-detail', params: { runId: log.runId } }"
                >
                  <code>{{ log.runId }}</code>
                </RouterLink>
                <span v-else class="muted-inline">-</span>
              </td>
              <td>{{ formatUtc(log.occurredAtUtc) }}</td>
            </tr>
            <tr v-if="!calls.length">
              <td colspan="6" class="muted-inline">暂无调用日志</td>
            </tr>
          </tbody>
        </table>
      </div>
      <div v-if="callsHasMore" class="form-row" style="justify-content: flex-end; margin-top: 10px">
        <button type="button" class="btn btn-sm" @click="loadCallsAnalytics(callsCursor || undefined)">加载更多</button>
      </div>
    </div>

    <!-- One-time API Key Secret Modal -->
    <div v-if="oneTimeKeyModal" class="modal-backdrop" role="dialog" aria-modal="true" aria-label="一次性 API 密钥">
      <div class="modal-panel">
        <h3 class="card-title" style="margin: 0">密钥已签发（仅显示一次！）</h3>
        <div class="secret-once-box">
          <strong>请立即复制并妥善保管。</strong>关闭此窗口后系统仅保留公开前缀（<code>{{ oneTimeKeyModal.key.keyPrefix }}</code>）与不可逆摘要，无法再次查看明文。
          <div class="secret-once-value">{{ oneTimeKeyModal.plainSecretOnce }}</div>
        </div>
        <div class="form-row" style="justify-content: flex-end">
          <button type="button" class="btn btn-primary" @click="copySecretOnce(oneTimeKeyModal.plainSecretOnce)">
            复制密钥
          </button>
          <button type="button" class="btn" @click="oneTimeKeyModal = null">我已保存，关闭</button>
        </div>
      </div>
    </div>
  </div>
</template>
