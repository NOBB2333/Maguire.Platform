<script setup lang="ts">
import { onMounted, reactive, ref, watch } from 'vue'
import { isAbortLikeError, isEndpointUnavailableError, platformApi } from '../api/client'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type {
  MonitoringSettingsDto,
  PlatformRoleRecord,
  PlatformUserSummary,
  RuntimeConnectionTestResult,
  RuntimeSettingsRecord,
} from '../types/platform'
import { formatUtc, stateBadgeClass } from '../utils/format'

const workspace = useWorkspaceContext()

const activeTab = ref<'runtimes' | 'users' | 'roles' | 'monitoring'>('runtimes')
const loading = ref(false)
const error = ref('')
const notice = ref('')

// Runtimes
const runtimes = ref<RuntimeSettingsRecord[]>([])
const testResults = reactive<Record<string, RuntimeConnectionTestResult>>({})
const testingId = ref('')
const rtForm = reactive({
  runtimeId: '',
  name: '',
  baseUrl: '',
  credentialRef: '',
  isEnabled: true,
})

// Users & Roles
const users = ref<PlatformUserSummary[]>([])
const roles = ref<PlatformRoleRecord[]>([])
const userForm = reactive({
  username: '',
  displayName: '',
  password: '',
  role: 'TenantOperator',
  tenantId: workspace.tenantId.value || 'default',
})

// Monitoring & Retention Settings
const monitoring = ref<MonitoringSettingsDto | null>(null)
const monForm = reactive({
  metricSamplingEnabled: true,
  samplingIntervalSeconds: 60,
  metricRetentionDays: 30,
  shortCacheTtlSeconds: 5,
})

function isRuntimeEnabled(rt: RuntimeSettingsRecord): boolean {
  return rt.isEnabled ?? rt.enabled ?? true
}

function getRuntimeHealthState(rt: RuntimeSettingsRecord): string | null {
  return rt.lastHealthState ?? rt.healthState ?? null
}

function getCapabilityFlags(res: RuntimeConnectionTestResult): Record<string, boolean> {
  if (res.capabilityFlags && Object.keys(res.capabilityFlags).length > 0) {
    return res.capabilityFlags
  }
  const raw = res.capabilities
  if (!raw || typeof raw !== 'object') return {}
  const out: Record<string, boolean> = {}
  for (const [k, v] of Object.entries(raw)) {
    if (typeof v === 'boolean') out[k] = v
  }
  if (!('supportsWorkerRunActivity' in out) && typeof out.supportsWorkerActivity === 'boolean') {
    out.supportsWorkerRunActivity = out.supportsWorkerActivity && out.supportsRunWorkers !== false
  }
  return out
}

const capabilityRows = [
  { key: 'supportsRunCatalog', label: 'F01 运行目录与汇总' },
  { key: 'supportsFailuresCatalog', label: 'F01 跨运行失败目录' },
  { key: 'supportsPlanExecutions', label: 'F02 计划列表与触发历史' },
  { key: 'supportsResourcesSnapshot', label: 'F03 资源快照' },
  { key: 'supportsWorkerRunActivity', label: 'F04 Worker/Run 双向活动' },
  { key: 'supportsRunAssets', label: 'F05 运行文件清单与鉴权流式读取' },
  { key: 'supportsPackageUpload', label: 'F06 流式 .spider 包上传' },
  { key: 'ecommerceEnabled', label: 'P14 电商示例开关 (Solutions:Ecommerce:Enabled)' },
] as const

function isCapabilityRowEnabled(key: (typeof capabilityRows)[number]['key']): boolean {
  const caps = workspace.capabilities.value
  if (caps[key]) return true
  if (key === 'supportsWorkerRunActivity') {
    const raw = caps.raw ?? {}
    if (raw.supportsWorkerActivity === true) return true
    if (Array.isArray(raw.features)) {
      return raw.features.some(
        (f) => typeof f === 'string' && (f === 'worker-activity' || f === 'run-workers'),
      )
    }
  }
  return false
}

async function loadAll() {
  const epoch = workspace.contextEpoch.value
  loading.value = true
  error.value = ''
  try {
    const [rtRes, roleRes, uRes, mRes] = await Promise.all([
      platformApi.listRuntimeSettings().catch((err) => {
        if (isEndpointUnavailableError(err)) return null
        throw err
      }),
      platformApi.listRoles().catch((err) => {
        if (isEndpointUnavailableError(err)) return null
        throw err
      }),
      platformApi.listUsers().catch(() => null),
      platformApi.getMonitoringSettings().catch((err) => {
        if (isEndpointUnavailableError(err)) return null
        throw err
      }),
    ])
    if (!workspace.isCurrentEpoch(epoch)) return
    if (rtRes) {
      runtimes.value = rtRes.items
      workspace.setRuntimes(
        rtRes.items.map((r) => ({
          runtimeId: r.runtimeId,
          name: r.name,
          baseUrl: r.baseUrl,
          enabled: isRuntimeEnabled(r),
          isDefault: r.isDefault,
          healthState: getRuntimeHealthState(r),
        })),
      )
    }
    if (roleRes) roles.value = roleRes.items
    if (uRes) users.value = uRes.items
    if (mRes) {
      monitoring.value = mRes
      monForm.metricSamplingEnabled = mRes.metricSamplingEnabled ?? true
      monForm.samplingIntervalSeconds = mRes.samplingIntervalSeconds ?? mRes.platformSamplingIntervalSeconds ?? 60
      monForm.metricRetentionDays = mRes.metricRetentionDays ?? mRes.platformRetentionDays ?? 30
      monForm.shortCacheTtlSeconds = mRes.shortCacheTtlSeconds ?? mRes.platformCacheTtlSeconds ?? 5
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

async function addRuntime() {
  if (!rtForm.runtimeId.trim() || !rtForm.name.trim() || !rtForm.baseUrl.trim()) {
    error.value = '请填写 Runtime ID、名称与 Base URL（不在此输入明文 Host 密钥，请填凭据引用 credentialRef）'
    return
  }
  error.value = ''
  try {
    await platformApi.createRuntimeSetting({
      runtimeId: rtForm.runtimeId.trim(),
      name: rtForm.name.trim(),
      baseUrl: rtForm.baseUrl.trim(),
      credentialRef: rtForm.credentialRef.trim() || undefined,
      isEnabled: rtForm.isEnabled,
    })
    rtForm.runtimeId = ''
    rtForm.name = ''
    rtForm.baseUrl = ''
    rtForm.credentialRef = ''
    notice.value = '运行域连接配置已保存。'
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function toggleRuntime(rt: RuntimeSettingsRecord) {
  error.value = ''
  const nextEnabled = !isRuntimeEnabled(rt)
  try {
    await platformApi.patchRuntimeSetting(rt.runtimeId, { isEnabled: nextEnabled })
    notice.value = `运行域 ${rt.runtimeId} 已${nextEnabled ? '启用' : '停用'}。`
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function runConnectionTest(runtimeId: string) {
  error.value = ''
  testingId.value = runtimeId
  try {
    const res = await platformApi.testRuntimeConnection(runtimeId)
    testResults[runtimeId] = res
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = `连接测试失败：${(e as Error).message}`
  } finally {
    testingId.value = ''
  }
}

async function addUser() {
  if (!userForm.username.trim() || !userForm.password.trim() || !userForm.tenantId.trim()) {
    error.value = '请完整填写用户名、密码与租户 ID'
    return
  }
  error.value = ''
  try {
    await platformApi.createUser({
      username: userForm.username.trim(),
      displayName: userForm.displayName.trim() || userForm.username.trim(),
      password: userForm.password,
      role: userForm.role,
      tenantId: userForm.tenantId.trim(),
    })
    userForm.username = ''
    userForm.displayName = ''
    userForm.password = ''
    notice.value = '平台用户已创建。'
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function updateUserRole(user: PlatformUserSummary, nextRole: string) {
  error.value = ''
  try {
    await platformApi.updateUser(user.userId, { role: nextRole })
    notice.value = `用户 ${user.username} 角色已更新为 ${nextRole}。`
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function toggleUserActive(user: PlatformUserSummary) {
  error.value = ''
  const nextActive = user.isActive === false
  try {
    await platformApi.updateUser(user.userId, { isActive: nextActive })
    notice.value = `用户 ${user.username} 已${nextActive ? '启用' : '停用（现有令牌立即失效）'}。`
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

async function saveMonitoring() {
  error.value = ''
  try {
    await platformApi.patchMonitoringSettings({
      metricSamplingEnabled: monForm.metricSamplingEnabled,
      samplingIntervalSeconds: Number(monForm.samplingIntervalSeconds),
      metricRetentionDays: Number(monForm.metricRetentionDays),
      shortCacheTtlSeconds: Number(monForm.shortCacheTtlSeconds),
    })
    notice.value = '平台采样与保留策略已持久化（Host 只读标志不可在平台端修改）。'
    await loadAll()
  } catch (e) {
    if (!isAbortLikeError(e)) error.value = (e as Error).message
  }
}

watch(() => [workspace.contextEpoch.value, workspace.refreshTick.value], loadAll)
onMounted(loadAll)
</script>

<template>
  <div class="content">
    <div v-if="error" class="error-banner">{{ error }}</div>
    <div v-if="notice" class="notice-banner notice-info">{{ notice }}</div>

    <div class="card">
      <div class="split-row">
        <div>
          <h3 class="card-title" style="margin: 0">P13 · 系统设置、运行域与权限管理</h3>
          <p class="muted-note">平台用户严禁读取任何 Host 明文密钥；所有只读 Host 配置均明确标明生效来源，不伪装为平台可改项。</p>
        </div>
        <button type="button" class="btn" :disabled="loading" @click="loadAll">刷新</button>
      </div>
    </div>

    <div class="card">
      <div class="tabs-bar">
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'runtimes' }" @click="activeTab = 'runtimes'">
          运行域连接与测试
        </button>
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'users' }" @click="activeTab = 'users'">
          用户与租户绑定
        </button>
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'roles' }" @click="activeTab = 'roles'">
          角色与权限矩阵
        </button>
        <button type="button" class="tab-btn" :class="{ active: activeTab === 'monitoring' }" @click="activeTab = 'monitoring'">
          监控与保留设置
        </button>
      </div>

      <!-- Runtimes Tab -->
      <template v-if="activeTab === 'runtimes'">
        <div class="form-row" style="margin-bottom: 12px">
          <input v-model="rtForm.runtimeId" placeholder="Runtime ID (如 staging)" />
          <input v-model="rtForm.name" placeholder="显示名称" />
          <input v-model="rtForm.baseUrl" placeholder="Base URL (如 http://host:5000)" style="min-width: 240px" />
          <input v-model="rtForm.credentialRef" placeholder="凭据引用 (credentialRef，非明文)" style="min-width: 210px" />
          <button type="button" class="btn btn-primary btn-sm" @click="addRuntime">新增运行域</button>
        </div>

        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>Runtime ID</th>
                <th>名称 / 地址</th>
                <th>凭据引用</th>
                <th>状态 / 健康</th>
                <th>操作</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="rt in runtimes" :key="rt.runtimeId">
                <td>
                  <code>{{ rt.runtimeId }}</code>
                  <span v-if="rt.isDefault" class="badge badge-info" style="margin-left: 4px">默认</span>
                </td>
                <td>
                  <div>{{ rt.name }}</div>
                  <div class="muted-inline"><code>{{ rt.baseUrl }}</code></div>
                </td>
                <td><code>{{ rt.credentialRef || 'env/default' }}</code></td>
                <td>
                  <span class="badge" :class="isRuntimeEnabled(rt) ? 'badge-ok' : 'badge-neutral'">
                    {{ isRuntimeEnabled(rt) ? '启用' : '停用' }}
                  </span>
                  <span
                    v-if="getRuntimeHealthState(rt)"
                    class="badge"
                    :class="stateBadgeClass(getRuntimeHealthState(rt) || '')"
                    style="margin-left: 4px"
                  >
                    {{ getRuntimeHealthState(rt) }}
                  </span>
                </td>
                <td>
                  <div class="cell-actions">
                    <button
                      type="button"
                      class="btn btn-sm btn-primary"
                      :disabled="testingId === rt.runtimeId"
                      @click="runConnectionTest(rt.runtimeId)"
                    >
                      {{ testingId === rt.runtimeId ? '测试中…' : '连接测试' }}
                    </button>
                    <button type="button" class="btn btn-sm" @click="toggleRuntime(rt)">
                      {{ isRuntimeEnabled(rt) ? '停用' : '启用' }}
                    </button>
                  </div>
                </td>
              </tr>
              <tr v-if="!runtimes.length">
                <td colspan="5" class="muted-inline">当前使用默认单一运行域（<code>{{ workspace.runtimeId.value }}</code>）</td>
              </tr>
            </tbody>
          </table>
        </div>

        <div v-for="(res, rid) in testResults" :key="rid" class="card-subtle" style="margin-top: 12px">
          <div class="split-row">
            <strong>连接测试结果：<code>{{ rid }}</code></strong>
            <span class="badge" :class="res.healthy ? 'badge-ok' : 'badge-err'">
              {{ res.healthy ? '健康' : '异常' }}
            </span>
          </div>
          <div class="stat-inline" style="margin-top: 6px">
            <span>Schema Version: <strong>V{{ res.schemaVersion ?? '-' }}</strong></span>
            <span>调用范围 (Scope): <code>{{ res.callerScope || '-' }}</code></span>
            <span v-if="res.latencyMs != null">耗时: {{ res.latencyMs }} ms</span>
            <span class="muted-inline">{{ formatUtc(res.testedAtUtc) }}</span>
          </div>
          <div v-if="res.message" class="muted-note">{{ res.message }}</div>
          <div class="form-row" style="margin-top: 6px">
            <span
              v-for="(enabled, cap) in getCapabilityFlags(res)"
              :key="cap"
              class="badge"
              :class="enabled ? 'badge-ok' : 'badge-neutral'"
            >
              {{ cap }}: {{ enabled ? '支持' : '未提供' }}
            </span>
          </div>
        </div>
      </template>

      <!-- Users Tab -->
      <template v-else-if="activeTab === 'users'">
        <div class="form-row" style="margin-bottom: 12px">
          <input v-model="userForm.username" placeholder="用户名" />
          <input v-model="userForm.displayName" placeholder="显示名称" />
          <input v-model="userForm.password" type="password" placeholder="初始密码" />
          <select v-model="userForm.role">
            <option value="PlatformAdmin">PlatformAdmin</option>
            <option value="TenantOperator">TenantOperator</option>
            <option value="BusinessAnalyst">BusinessAnalyst</option>
          </select>
          <input v-model="userForm.tenantId" placeholder="绑定租户 ID" />
          <button type="button" class="btn btn-primary btn-sm" @click="addUser">创建用户</button>
          <RouterLink class="btn btn-sm" :to="{ name: 'datasources' }">数据源授权 (P08)</RouterLink>
        </div>

        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>用户名</th>
                <th>显示名</th>
                <th>租户</th>
                <th>角色</th>
                <th>状态</th>
                <th>权限数</th>
                <th>操作</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="u in users" :key="u.userId">
                <td><code>{{ u.username }}</code></td>
                <td>{{ u.displayName }}</td>
                <td><code>{{ u.tenantId }}</code></td>
                <td>
                  <select :value="u.role" @change="updateUserRole(u, ($event.target as HTMLSelectElement).value)">
                    <option value="PlatformAdmin">PlatformAdmin</option>
                    <option value="TenantOperator">TenantOperator</option>
                    <option value="BusinessAnalyst">BusinessAnalyst</option>
                  </select>
                </td>
                <td>
                  <span class="badge" :class="u.isActive !== false ? 'badge-ok' : 'badge-err'">
                    {{ u.isActive !== false ? '启用' : '已停用' }}
                  </span>
                </td>
                <td>{{ u.permissions.length }}</td>
                <td>
                  <button
                    type="button"
                    class="btn btn-sm"
                    :disabled="u.userId === workspace.user.value?.userId"
                    @click="toggleUserActive(u)"
                  >
                    {{ u.isActive !== false ? '停用' : '启用' }}
                  </button>
                </td>
              </tr>
              <tr v-if="!users.length">
                <td colspan="7" class="muted-inline">暂无用户列表</td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>

      <!-- Roles Tab -->
      <template v-else-if="activeTab === 'roles'">
        <div class="table-scroll">
          <table class="data-table">
            <thead>
              <tr>
                <th>角色名</th>
                <th>说明</th>
                <th>已授予权限</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="r in roles" :key="r.roleName">
                <td><code>{{ r.roleName }}</code></td>
                <td>{{ r.description }}</td>
                <td>
                  <div class="cell-actions">
                    <span v-for="p in r.permissions" :key="p" class="badge badge-neutral">{{ p }}</span>
                  </div>
                </td>
              </tr>
              <tr v-if="!roles.length">
                <td colspan="3" class="muted-inline">暂无角色定义</td>
              </tr>
            </tbody>
          </table>
        </div>
      </template>

      <!-- Monitoring & Host Capabilities Tab -->
      <template v-else>
        <div v-if="monitoring" class="card-subtle" style="margin-bottom: 14px">
          <h4 class="sub-heading">Platform 监控与历史保留参数（可修改）</h4>
          <div class="form-grid">
            <div class="form-field">
              <label for="mon-enabled">启用指标采样</label>
              <label class="stat-inline">
                <input id="mon-enabled" v-model="monForm.metricSamplingEnabled" type="checkbox" />
                {{ monForm.metricSamplingEnabled ? '已启用' : '已暂停' }}
              </label>
            </div>
            <div class="form-field">
              <label for="mon-interval">采样周期 (秒，10..3600)</label>
              <input id="mon-interval" v-model.number="monForm.samplingIntervalSeconds" type="number" min="10" max="3600" />
            </div>
            <div class="form-field">
              <label for="mon-retention">历史桶保留天数 (1..365)</label>
              <input id="mon-retention" v-model.number="monForm.metricRetentionDays" type="number" min="1" max="365" />
            </div>
            <div class="form-field">
              <label for="mon-cache">短缓存 TTL (秒，1..10)</label>
              <input id="mon-cache" v-model.number="monForm.shortCacheTtlSeconds" type="number" min="1" max="10" />
            </div>
          </div>
          <div class="form-row" style="justify-content: flex-end; margin-top: 10px">
            <button type="button" class="btn btn-primary btn-sm" @click="saveMonitoring">保存平台策略</button>
          </div>
        </div>

        <div v-if="monitoring?.hostReadOnlyFlags?.length" class="card-subtle" style="margin-bottom: 14px">
          <h4 class="sub-heading">Host 只读生效参数（平台端不可修改，仅展示来源）</h4>
          <table class="data-table">
            <thead>
              <tr>
                <th>参数名</th>
                <th>生效值</th>
                <th>生效来源</th>
                <th>说明</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="flag in monitoring.hostReadOnlyFlags" :key="flag.key">
                <td><code>{{ flag.name || flag.key }}</code></td>
                <td><code>{{ flag.value || '未配置' }}</code></td>
                <td><span class="badge badge-neutral">{{ flag.source || 'Host Configuration (只读)' }}</span></td>
                <td class="muted-inline">{{ flag.description || '-' }}</td>
              </tr>
            </tbody>
          </table>
        </div>

        <h4 class="sub-heading">当前运行域能力协商状态（只读）</h4>
        <table class="data-table">
          <thead>
            <tr>
              <th>能力项</th>
              <th>状态</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in capabilityRows" :key="row.key">
              <td>{{ row.label }}</td>
              <td>
                <span class="badge" :class="isCapabilityRowEnabled(row.key) ? 'badge-ok' : 'badge-warn'">
                  {{ isCapabilityRowEnabled(row.key) ? '已启用' : '未启用 / 待对接' }}
                </span>
              </td>
            </tr>
          </tbody>
        </table>
      </template>
    </div>
  </div>
</template>
