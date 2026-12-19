<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { getStoredToken, isAbortLikeError, platformApi, setStoredToken } from './api/client'
import { useWorkspaceContext } from './composables/useWorkspaceContext'
import type { TimeRangePreset } from './types/platform'

interface NavItem {
  name: string
  path: string
  code: string
  label: string
  group: string
  permission?: string
  requiresEcommerce?: boolean
}

const route = useRoute()
const router = useRouter()
const workspace = useWorkspaceContext()

const loginError = ref('')
const loginForm = reactive({ username: '', password: '' })
const showCustomRange = ref(false)
const customFromUtc = ref('')
const customToUtc = ref('')
const rangeError = ref('')

const navGroupsOrder = ['运行监控', '调度与任务', '资源与数据', '开放与治理', '行业示例'] as const

const navGroups = computed(() => {
  const items: NavItem[] = router
    .getRoutes()
    .filter((r) => r.meta.showInNav && typeof r.name === 'string')
    .filter((r) => !r.meta.requiresEcommerce || workspace.ecommerceEnabled.value)
    .filter((r) => workspace.hasPermission(r.meta.permission))
    .map((r) => ({
      name: String(r.name),
      path: r.path,
      code: r.meta.code ?? '',
      label: r.meta.navLabel ?? r.meta.title ?? String(r.name),
      group: r.meta.navGroup ?? '运行监控',
      permission: r.meta.permission,
      requiresEcommerce: r.meta.requiresEcommerce,
    }))

  return navGroupsOrder
    .map((group) => ({
      group,
      items: items.filter((item) => item.group === group),
    }))
    .filter((section) => section.items.length > 0)
})

const currentHeaderTitle = computed(() => {
  const code = route.meta.code ? `${route.meta.code} · ` : ''
  return `${code}${route.meta.title ?? 'Maguire Platform'}`
})

const noticeMessage = computed(() => {
  const notice = typeof route.query.notice === 'string' ? route.query.notice : ''
  if (notice === 'ecommerce-disabled') {
    return '电商示例模块当前未启用（Solutions:Ecommerce:Enabled = false），已返回综合看板。'
  }
  if (notice === 'unauthorized') {
    return '当前账号无权访问目标页面，已返回综合看板。'
  }
  return ''
})

const viewKey = computed(
  () => `${workspace.runtimeId.value}:${workspace.tenantId.value}:${workspace.contextEpoch.value}`,
)

async function hydrateCapabilities() {
  if (!workspace.user.value) return
  const epoch = workspace.contextEpoch.value
  try {
    const overview = await platformApi.getMonitoringOverview()
    if (!workspace.isCurrentEpoch(epoch)) return
    workspace.applyWorkspaceCapabilitiesFromOverview(overview)
  } catch (e) {
    if (isAbortLikeError(e)) return
    // Keep conservative legacy-id-only / ecommerceEnabled=false defaults when probe is unavailable or unauthorized.
  }
}

async function restoreSession() {
  if (!getStoredToken()) return
  try {
    const me = await platformApi.me()
    workspace.setUser(me)
    await hydrateCapabilities()
  } catch {
    setStoredToken(null)
    workspace.clearOnLogout()
  }
}

async function handleLogin() {
  loginError.value = ''
  try {
    const res = await platformApi.login(loginForm.username, loginForm.password)
    setStoredToken(res.accessToken)
    workspace.setUser(res.user)
    loginForm.password = ''
    await hydrateCapabilities()
  } catch (e) {
    loginError.value = (e as Error).message
  }
}

function logout() {
  setStoredToken(null)
  workspace.clearOnLogout()
}

function onRuntimeChange(event: Event) {
  const target = event.target as HTMLSelectElement
  if (workspace.setRuntimeId(target.value)) {
    void hydrateCapabilities()
  }
}

function onTenantChange(event: Event) {
  const target = event.target as HTMLSelectElement
  workspace.setTenantId(target.value)
}

function onPresetChange(event: Event) {
  const value = (event.target as HTMLSelectElement).value as TimeRangePreset
  rangeError.value = ''
  if (value === 'custom') {
    showCustomRange.value = true
    customFromUtc.value = workspace.timeRange.value.fromUtc
    customToUtc.value = workspace.timeRange.value.toUtc
    return
  }
  showCustomRange.value = false
  workspace.setTimeRangePreset(value)
}

function applyCustomUtcRange() {
  rangeError.value = ''
  const ok = workspace.setCustomUtcRange(customFromUtc.value, customToUtc.value)
  if (!ok) {
    rangeError.value = '请输入合法的 UTC ISO 时间且开始时间必须早于结束时间。'
  }
}

function dismissNotice() {
  const nextQuery = { ...route.query }
  delete nextQuery.notice
  void router.replace({ query: nextQuery })
}

function isNavActive(itemName: string): boolean {
  if (route.name === itemName) return true
  if (itemName === 'spiders' && route.name === 'spider-detail') return true
  if (itemName === 'runs' && route.name === 'run-detail') return true
  if (itemName === 'plans' && route.name === 'plan-detail') return true
  if (itemName === 'cluster' && route.name === 'worker-detail') return true
  if (itemName === 'open-api' && route.name === 'open-api-app-detail') return true
  return false
}

watch(
  () => workspace.ecommerceEnabled.value,
  (enabled) => {
    if (!enabled && route.meta.requiresEcommerce) {
      void router.replace({ name: 'overview', query: { notice: 'ecommerce-disabled' } })
    }
  },
)

onMounted(restoreSession)
</script>

<template>
  <div v-if="!workspace.user.value" style="min-height: 100vh; display: grid; place-items: center; background: #0f172a">
    <div class="card" style="width: 380px">
      <h2 class="card-title" style="font-size: 18px">Maguire Platform 管理平台</h2>
      <p style="font-size: 13px; color: #64748b; margin-top: 0">
        通过 Maguire Open Control API 接入 · 请使用平台账号登录
      </p>
      <div v-if="loginError" class="error-banner" style="margin-bottom: 10px">{{ loginError }}</div>
      <div style="display: flex; flex-direction: column; gap: 10px">
        <input v-model="loginForm.username" placeholder="用户名" />
        <input v-model="loginForm.password" type="password" placeholder="密码" @keyup.enter="handleLogin" />
        <button class="btn btn-primary" @click="handleLogin">登录</button>
      </div>
    </div>
  </div>

  <div v-else class="layout-shell">
    <aside class="sidebar">
      <div class="brand">
        <div class="brand-title">Maguire Platform</div>
        <div class="brand-sub">分布式采集业务运营控制台</div>
      </div>

      <nav aria-label="主导航">
        <div v-for="section in navGroups" :key="section.group" class="nav-group">
          <div class="nav-group-title">{{ section.group }}</div>
          <RouterLink
            v-for="item in section.items"
            :key="item.name"
            :to="{ name: item.name }"
            class="nav-item"
            :class="{ active: isNavActive(item.name) }"
          >
            <span class="nav-code">{{ item.code }}</span>
            <span>{{ item.label }}</span>
          </RouterLink>
        </div>
      </nav>
    </aside>

    <main class="main-area">
      <header class="topbar">
        <div class="topbar-title">{{ currentHeaderTitle }}</div>

        <div class="topbar-controls">
          <label class="topbar-field" title="运行域环境">
            <span>环境</span>
            <select :value="workspace.runtimeId.value" aria-label="运行域选择" @change="onRuntimeChange">
              <option v-for="rt in workspace.runtimes.value" :key="rt.runtimeId" :value="rt.runtimeId" :disabled="!rt.enabled">
                {{ rt.name }}
              </option>
            </select>
          </label>

          <label class="topbar-field" title="当前租户">
            <span>租户</span>
            <select
              v-if="workspace.availableTenants.value.length > 1"
              :value="workspace.tenantId.value"
              aria-label="租户选择"
              @change="onTenantChange"
            >
              <option v-for="t in workspace.availableTenants.value" :key="t" :value="t">{{ t }}</option>
            </select>
            <span v-else class="badge">{{ workspace.tenantId.value || workspace.user.value.tenantId }}</span>
          </label>

          <label class="topbar-field" title="UTC 时间范围 [from, to)">
            <span>UTC</span>
            <select :value="workspace.timeRange.value.preset" aria-label="时间范围" @change="onPresetChange">
              <option value="15m">近 15 分钟</option>
              <option value="1h">近 1 小时</option>
              <option value="6h">近 6 小时</option>
              <option value="24h">近 24 小时</option>
              <option value="7d">近 7 天</option>
              <option value="custom">自定义 UTC</option>
            </select>
          </label>

          <button type="button" class="btn btn-sm" @click="workspace.triggerManualRefresh()">刷新</button>
          <span class="badge badge-ok">{{ workspace.user.value.username }} ({{ workspace.user.value.role }})</span>
          <button type="button" class="btn btn-sm" @click="logout">退出登录</button>
        </div>
      </header>

      <div v-if="showCustomRange" class="custom-range-bar">
        <div class="form-row">
          <span class="muted-inline">自定义 UTC 区间 [from, to)：</span>
          <input v-model="customFromUtc" placeholder="2026-12-19T00:00:00Z" style="min-width: 220px" />
          <input v-model="customToUtc" placeholder="2026-12-19T01:00:00Z" style="min-width: 220px" />
          <button type="button" class="btn btn-primary btn-sm" @click="applyCustomUtcRange">应用</button>
          <button type="button" class="btn btn-sm" @click="showCustomRange = false">收起</button>
          <span v-if="rangeError" class="range-error">{{ rangeError }}</span>
        </div>
      </div>

      <div v-if="noticeMessage" class="shell-notice">
        <span>{{ noticeMessage }}</span>
        <button type="button" class="btn btn-sm" @click="dismissNotice">知道了</button>
      </div>

      <RouterView :key="viewKey" />
    </main>
  </div>
</template>
