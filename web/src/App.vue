<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { getStoredToken, platformApi, setStoredToken } from './api/client'
import type { PlatformUserSummary } from './types/platform'
import OverviewView from './views/OverviewView.vue'
import DataSourcesView from './views/DataSourcesView.vue'
import SpidersView from './views/SpidersView.vue'
import RunsAndPlansView from './views/RunsAndPlansView.vue'
import TasksReplayView from './views/TasksReplayView.vue'
import EcommerceProductsView from './views/EcommerceProductsView.vue'
import AlertsAndAuditView from './views/AlertsAndAuditView.vue'

type TabKey = 'overview' | 'datasources' | 'spiders' | 'runs' | 'tasks' | 'products' | 'alerts'

const tabs: Array<{ key: TabKey; label: string }> = [
  { key: 'overview', label: '运行总览 (Cluster & Workers)' },
  { key: 'datasources', label: '数据源与配额 (Data Sources)' },
  { key: 'spiders', label: 'Spider 制品与版本' },
  { key: 'runs', label: '采集运行与计划 (Runs & Plans)' },
  { key: 'tasks', label: '失败任务与重放 (Replay)' },
  { key: 'products', label: '电商商品数据与导出 (vxe-table)' },
  { key: 'alerts', label: '告警与操作审计 (Audit)' },
]

const activeTab = ref<TabKey>('overview')
const user = ref<PlatformUserSummary | null>(null)
const loginError = ref('')
const loginForm = reactive({ username: '', password: '' })

async function restoreSession() {
  if (!getStoredToken()) return
  try {
    user.value = await platformApi.me()
  } catch {
    setStoredToken(null)
    user.value = null
  }
}

async function handleLogin() {
  loginError.value = ''
  try {
    const res = await platformApi.login(loginForm.username, loginForm.password)
    setStoredToken(res.accessToken)
    user.value = res.user
  } catch (e) {
    loginError.value = (e as Error).message
  }
}

function logout() {
  setStoredToken(null)
  user.value = null
}

onMounted(restoreSession)
</script>

<template>
  <div v-if="!user" style="min-height: 100vh; display: grid; place-items: center; background: #0f172a">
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
      <button
        v-for="tab in tabs"
        :key="tab.key"
        class="nav-item"
        :class="{ active: activeTab === tab.key }"
        @click="activeTab = tab.key"
      >
        {{ tab.label }}
      </button>
    </aside>

    <main class="main-area">
      <header class="topbar">
        <div style="font-weight: 600; font-size: 14px">
          {{ tabs.find((t) => t.key === activeTab)?.label }}
        </div>
        <div class="form-row">
          <span class="badge">租户: {{ user.tenantId }}</span>
          <span class="badge badge-ok">{{ user.username }} ({{ user.role }})</span>
          <button class="btn" @click="logout">退出登录</button>
        </div>
      </header>

      <OverviewView v-if="activeTab === 'overview'" />
      <DataSourcesView v-else-if="activeTab === 'datasources'" :tenant-id="user.tenantId" />
      <SpidersView v-else-if="activeTab === 'spiders'" />
      <RunsAndPlansView v-else-if="activeTab === 'runs'" />
      <TasksReplayView v-else-if="activeTab === 'tasks'" />
      <EcommerceProductsView v-else-if="activeTab === 'products'" />
      <AlertsAndAuditView v-else-if="activeTab === 'alerts'" />
    </main>
  </div>
</template>
