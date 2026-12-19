import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { useWorkspaceContext } from '../composables/useWorkspaceContext'
import type { PlatformRouteName } from '../types/platform'
import OverviewView from '../views/OverviewView.vue'
import SpiderCatalogView from '../views/SpiderCatalogView.vue'
import SpidersView from '../views/SpidersView.vue'
import RunsAndPlansView from '../views/RunsAndPlansView.vue'
import RunDetailView from '../views/RunDetailView.vue'
import PlansView from '../views/PlansView.vue'
import TasksReplayView from '../views/TasksReplayView.vue'
import ClusterView from '../views/ClusterView.vue'
import DataSourcesView from '../views/DataSourcesView.vue'
import ActivityView from '../views/ActivityView.vue'
import ResultsView from '../views/ResultsView.vue'
import OpenApiView from '../views/OpenApiView.vue'
import AlertsAndAuditView from '../views/AlertsAndAuditView.vue'
import SettingsView from '../views/SettingsView.vue'

export interface PlatformRouteMeta {
  title: string
  navLabel?: string
  navGroup?: '运行监控' | '调度与任务' | '资源与数据' | '开放与治理' | '行业示例'
  code: string
  permission?: string
  requiresEcommerce?: boolean
  showInNav?: boolean
}

declare module 'vue-router' {
  interface RouteMeta extends PlatformRouteMeta {}
}

export const platformRoutes: RouteRecordRaw[] = [
  {
    path: '/',
    redirect: { name: 'overview' },
  },
  {
    path: '/overview',
    name: 'overview' satisfies PlatformRouteName,
    component: OverviewView,
    meta: {
      code: 'P01',
      title: '综合看板',
      navLabel: '综合看板',
      navGroup: '运行监控',
      showInNav: true,
    },
  },
  {
    path: '/spiders',
    name: 'spiders' satisfies PlatformRouteName,
    component: SpiderCatalogView,
    meta: {
      code: 'P02',
      title: 'Spider 目录',
      navLabel: 'Spider 目录',
      navGroup: '调度与任务',
      permission: 'spiders:read',
      showInNav: true,
    },
  },
  {
    path: '/spiders/:spiderId',
    name: 'spider-detail' satisfies PlatformRouteName,
    component: SpiderCatalogView,
    props: true,
    meta: {
      code: 'P02',
      title: 'Spider 详情',
      permission: 'spiders:read',
      showInNav: false,
    },
  },
  {
    path: '/packages',
    name: 'packages' satisfies PlatformRouteName,
    component: SpidersView,
    meta: {
      code: 'P03',
      title: '包与版本',
      navLabel: '包与版本',
      navGroup: '调度与任务',
      permission: 'spiders:read',
      showInNav: true,
    },
  },
  {
    path: '/runs',
    name: 'runs' satisfies PlatformRouteName,
    component: RunsAndPlansView,
    meta: {
      code: 'P04',
      title: '运行管理',
      navLabel: '运行管理',
      navGroup: '调度与任务',
      permission: 'runs:read',
      showInNav: true,
    },
  },
  {
    path: '/runs/:runId',
    name: 'run-detail' satisfies PlatformRouteName,
    component: RunDetailView,
    props: true,
    meta: {
      code: 'P04',
      title: '运行详情',
      permission: 'runs:read',
      showInNav: false,
    },
  },
  {
    path: '/plans',
    name: 'plans' satisfies PlatformRouteName,
    component: PlansView,
    meta: {
      code: 'P05',
      title: '采集计划',
      navLabel: '采集计划',
      navGroup: '调度与任务',
      permission: 'runs:read',
      showInNav: true,
    },
  },
  {
    path: '/plans/:planId',
    name: 'plan-detail' satisfies PlatformRouteName,
    component: PlansView,
    props: true,
    meta: {
      code: 'P05',
      title: '计划详情',
      permission: 'runs:read',
      showInNav: false,
    },
  },
  {
    path: '/failures',
    name: 'failures' satisfies PlatformRouteName,
    component: TasksReplayView,
    meta: {
      code: 'P06',
      title: '失败与重放',
      navLabel: '失败与重放',
      navGroup: '调度与任务',
      permission: 'runs:read',
      showInNav: true,
    },
  },
  {
    path: '/cluster',
    name: 'cluster' satisfies PlatformRouteName,
    component: ClusterView,
    meta: {
      code: 'P07',
      title: '集群与分区',
      navLabel: '集群与分区',
      navGroup: '运行监控',
      permission: 'cluster:observe',
      showInNav: true,
    },
  },
  {
    path: '/cluster/workers/:workerId',
    name: 'worker-detail' satisfies PlatformRouteName,
    component: ClusterView,
    props: true,
    meta: {
      code: 'P07',
      title: 'Worker 节点详情',
      permission: 'cluster:observe',
      showInNav: false,
    },
  },
  {
    path: '/datasources',
    name: 'datasources' satisfies PlatformRouteName,
    component: DataSourcesView,
    meta: {
      code: 'P08',
      title: '数据源与配额',
      navLabel: '数据源与配额',
      navGroup: '资源与数据',
      permission: 'datasources:read',
      showInNav: true,
    },
  },
  {
    path: '/activity',
    name: 'activity' satisfies PlatformRouteName,
    component: ActivityView,
    meta: {
      code: 'P09',
      title: '采集活动',
      navLabel: '采集活动',
      navGroup: '运行监控',
      permission: 'cluster:observe',
      showInNav: true,
    },
  },
  {
    path: '/results',
    name: 'results' satisfies PlatformRouteName,
    component: ResultsView,
    meta: {
      code: 'P10',
      title: '通用结果与文件',
      navLabel: '通用结果与文件',
      navGroup: '资源与数据',
      permission: 'results:read',
      showInNav: true,
    },
  },
  {
    path: '/open-api',
    name: 'open-api' satisfies PlatformRouteName,
    component: OpenApiView,
    meta: {
      code: 'P11',
      title: '客户与开放 API',
      navLabel: '客户与开放 API',
      navGroup: '开放与治理',
      permission: 'users:manage',
      showInNav: true,
    },
  },
  {
    path: '/open-api/apps/:appId',
    name: 'open-api-app-detail' satisfies PlatformRouteName,
    component: OpenApiView,
    props: true,
    meta: {
      code: 'P11',
      title: '客户应用详情',
      permission: 'users:manage',
      showInNav: false,
    },
  },
  {
    path: '/alerts',
    name: 'alerts' satisfies PlatformRouteName,
    component: AlertsAndAuditView,
    meta: {
      code: 'P12',
      title: '告警与审计',
      navLabel: '告警与审计',
      navGroup: '开放与治理',
      permission: 'alerts:read',
      showInNav: true,
    },
  },
  {
    path: '/settings',
    name: 'settings' satisfies PlatformRouteName,
    component: SettingsView,
    meta: {
      code: 'P13',
      title: '系统设置',
      navLabel: '系统设置',
      navGroup: '开放与治理',
      permission: 'users:manage',
      showInNav: true,
    },
  },
  {
    path: '/solutions/ecommerce',
    name: 'ecommerce' satisfies PlatformRouteName,
    // Strictly lazy-loaded so the ecommerce bundle chunk is never fetched when disabled.
    component: () => import('../views/EcommerceProductsView.vue'),
    meta: {
      code: 'P14',
      title: '电商商品示例',
      navLabel: '电商商品示例',
      navGroup: '行业示例',
      permission: 'results:read',
      requiresEcommerce: true,
      showInNav: true,
    },
  },
  {
    path: '/:pathMatch(.*)*',
    redirect: { name: 'overview' },
  },
]

export const router = createRouter({
  history: createWebHistory(),
  routes: platformRoutes,
  scrollBehavior(to, from, savedPosition) {
    if (savedPosition) {
      return savedPosition
    }
    if (to.hash) {
      return { el: to.hash }
    }
    if (to.path === from.path) {
      return false
    }
    return { top: 0 }
  },
})

router.beforeEach((to) => {
  const workspace = useWorkspaceContext()

  // Block disabled ecommerce solution BEFORE Vue Router downloads the lazy chunk.
  if (to.meta.requiresEcommerce && !workspace.ecommerceEnabled.value) {
    return { name: 'overview', query: { notice: 'ecommerce-disabled' } }
  }

  if (workspace.user.value && to.meta.permission && !workspace.hasPermission(to.meta.permission)) {
    return { name: 'overview', query: { notice: 'unauthorized' } }
  }

  return true
})
