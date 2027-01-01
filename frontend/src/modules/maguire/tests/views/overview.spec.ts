import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import OverviewView from '@/modules/maguire/views/overview/index.vue'
import {
  mgAlerts,
  mgCalls,
  mgCluster,
  mgDashboard,
  mgPackages,
  mgPlans,
  mgResources,
  mgResults,
  mgRuns,
  mgRuntimes,
  mgServices,
  mgSpiders,
  mgTraces,
} from '~/contracts'
import { i18n } from '~/locales'
import { useAuthStore } from '~/stores'

vi.mock('~/contracts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('~/contracts')>()
  return {
    ...actual,
    mgRuntimes: {
      ...actual.mgRuntimes,
      list: vi.fn(),
    },
    mgDashboard: {
      ...actual.mgDashboard,
      overview: vi.fn(),
      trends: vi.fn(),
      outputStats: vi.fn(),
      coverage: vi.fn(),
    },
    mgCalls: {
      ...actual.mgCalls,
      summary: vi.fn(),
    },
    mgResults: {
      ...actual.mgResults,
      datasets: vi.fn(),
    },
    mgCluster: {
      ...actual.mgCluster,
      topology: vi.fn(),
    },
    mgResources: {
      ...actual.mgResources,
      blocking: vi.fn(),
    },
    mgAlerts: {
      ...actual.mgAlerts,
      incidents: vi.fn(),
      rules: vi.fn(),
    },
    mgRuns: {
      ...actual.mgRuns,
      list: vi.fn(),
    },
    mgSpiders: {
      ...actual.mgSpiders,
      list: vi.fn(),
    },
    mgPlans: {
      ...actual.mgPlans,
      list: vi.fn(),
    },
    mgPackages: {
      ...actual.mgPackages,
      list: vi.fn(),
    },
    mgServices: {
      ...actual.mgServices,
      list: vi.fn(),
    },
    mgTraces: {
      ...actual.mgTraces,
      byRun: vi.fn(),
    },
  }
})

/** 创建测试用内存路由 */
async function createTestRouter() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/maguire/overview', component: OverviewView },
      {
        path: '/maguire/runs',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/results',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/alerts',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/cluster',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/resources',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/services',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/calls',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/spiders',
        component: { template: '<div />' },
      },
      {
        path: '/maguire/plans',
        component: { template: '<div />' },
      },
    ],
  })
  await router.push('/maguire/overview')
  await router.isReady()
  return router
}

/** 通用图表与图标桩，避免 jsdom 缺少 ResizeObserver/SVG 布局计算 */
const commonStubs = {
  XhCartesianChartRoot: true,
  XhCartesianChartLegend: true,
  XhCartesianChartViewport: true,
  XhCartesianChartPlot: true,
  XhCartesianChartEmpty: true,
  XhCartesianChartZoomSlider: true,
  XhCartesianChartTooltip: true,
  XhPieChartRoot: true,
  XhHierarchyChartRoot: true,
  XhHierarchyChartViewport: true,
  XhHierarchyChartPlot: true,
  XhHierarchyChartEmpty: true,
  XhHierarchyChartTooltip: true,
  XhSparkline: true,
}

describe('maguire overview view', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    const auth = useAuthStore()
    vi.spyOn(auth, 'can').mockReturnValue(true)

    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [],
      total: 0,
      page: { index: 1, size: 100 },
    })
    vi.mocked(mgDashboard.overview).mockResolvedValue({
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      configuredRuntimes: 2,
      reachableRuntimes: 2,
      activeRuns: 4,
      onlineWorkers: 6,
      recentFailures: 1,
      browserActiveSessions: 3,
      openIncidents: 2,
      apiCalls24h: 1200,
      apiSuccessRate24h: 99.2,
      runtimes: [
        {
          runtimeCode: 'prod-1',
          name: 'Prod One',
          coverage: 'complete',
          lastHealthState: 'Healthy',
          activeRuns: 4,
          onlineWorkers: 6,
          recentFailures: 1,
          errorMessage: null,
        },
      ],
    })
    vi.mocked(mgDashboard.trends).mockResolvedValue({
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      points: [
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'all',
          metricName: 'active_runs',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:00:00Z',
          sampleCount: 1,
          latestValue: 3,
          minValue: 3,
          maxValue: 3,
          deltaValue: 0,
        },
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'all',
          metricName: 'active_runs',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:05:00Z',
          sampleCount: 1,
          latestValue: 4,
          minValue: 4,
          maxValue: 4,
          deltaValue: 0,
        },
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'all',
          metricName: 'browser_active_sessions',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:05:00Z',
          sampleCount: 1,
          latestValue: 2,
          minValue: 2,
          maxValue: 2,
          deltaValue: 0,
        },
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'all',
          metricName: 'failures',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:05:00Z',
          sampleCount: 1,
          latestValue: 1,
          minValue: 1,
          maxValue: 1,
          deltaValue: 1,
        },
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'all',
          metricName: 'queue_wait_ms',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:05:00Z',
          sampleCount: 1,
          latestValue: 120,
          minValue: 80,
          maxValue: 120,
          deltaValue: 0,
        },
      ],
    })
    vi.mocked(mgDashboard.outputStats).mockResolvedValue({
      coverage: 'complete',
      runtimeCode: 'prod-1',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      summary: {
        validRecordCount: 5400,
        totalJsonBytes: 1048576,
        fileReferenceCount: 120,
        totalLogicalBytes: 10485760,
        deduplicatedPhysicalBytes: 4194304,
        dedupSavingsBytes: 6291456,
      },
      errorMessage: null,
    })
    vi.mocked(mgDashboard.coverage).mockResolvedValue({
      coverage: 'complete',
      coverageMode: 'runtime-health',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      items: [
        {
          runtimeCode: 'prod-1',
          name: 'Prod One',
          baseUrl: 'https://mg.example.com',
          isEnabled: true,
          coverage: 'complete',
          lastHealthState: 'Healthy',
          dbEngine: 'PostgreSQL',
          schemaVersion: '11',
          latencyMs: 24,
          lastTestedAtUtc: '2026-12-27T00:00:00Z',
          errorMessage: null,
        },
      ],
    })
    vi.mocked(mgCalls.summary).mockResolvedValue({
      windowHours: 24,
      totalCalls: 1200,
      succeededCalls: 1190,
      failedCalls: 6,
      rejectedCalls: 4,
      asyncJobs: 12,
      successRate: 99.2,
      avgDurationMs: 42.5,
      p95DurationMs: 115,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      buckets: [
        {
          bucketUtc: '2026-12-27T00:00:00Z',
          totalCalls: 600,
          succeededCalls: 595,
          failedCalls: 3,
          rejectedCalls: 2,
          avgDurationMs: 40,
        },
        {
          bucketUtc: '2026-12-27T01:00:00Z',
          totalCalls: 600,
          succeededCalls: 595,
          failedCalls: 3,
          rejectedCalls: 2,
          avgDurationMs: 45,
        },
      ],
    })
    vi.mocked(mgResults.datasets).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      items: [
        {
          schemaId: 'gaokao.schools',
          tableName: 'tbl_gaokao_school',
          spiderId: 'gaokao-schools',
          displayName: '院校档案',
          columns: ['school_id', 'name'],
          rowCount: 2968,
          latestRunId: '1089',
          latestCollectedAtUtc: '2026-12-27T00:00:00Z',
          packageId: 'maguire.gaokao',
          totalSizeBytes: 2097152,
          tableSizeBytes: 1572864,
          indexSizeBytes: 524288,
          columnCount: 42,
        },
      ],
      errorMessage: null,
      database: {
        engine: 'PostgreSQL',
        databaseName: 'maguire_runtime',
        schemaName: 'datasets',
        serverVersion: '17.2',
        databaseSizeBytes: 52428800,
        datasetsTotalSizeBytes: 2097152,
        tableCount: 1,
        totalRowCount: 2968,
      },
    })
    vi.mocked(mgCluster.topology).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      workerCount: 1,
      partitionCount: 4,
      capabilities: null,
      workers: [
        {
          workerId: 'worker-nucbox-01',
          zone: 'lan-home',
          state: 'Healthy',
          hostRole: 'All',
          workerConcurrency: 8,
        },
      ],
      partitions: [
        { partitionId: 'p-0', ownerWorkerId: 'worker-nucbox-01', phase: 'Active' },
      ],
      workerActivities: {
        'worker-nucbox-01': {
          state: 'Healthy',
          hostRole: 'All',
          workerConcurrency: 8,
          isStale: false,
          processSample: {
            processCpuPercent: 2.3,
            workingSetBytes: 268435456,
          },
          activities: [],
        },
      },
      errorMessage: null,
    })
    vi.mocked(mgResources.blocking).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      waiterCount: 0,
      browserActiveSessions: 0,
      queueWaitMs: 0,
      rawSnapshot: {
        totalHttpInUse: 2,
        totalDownloadsInUse: 0,
        totalBrowserProcessCount: 0,
        currentWorkerBufferedBytes: 1024,
        maxBufferedBytesPerWorker: 65536,
        scopes: [],
      },
      errorMessage: null,
      entries: [],
    })
    vi.mocked(mgAlerts.incidents).mockResolvedValue({
      items: [
        {
          id: 'inc-open',
          ruleId: 'rule-1',
          runtimeCode: 'prod-1',
          targetKey: 'spider:gaokao',
          severity: 'warning',
          status: 'open',
          occurrenceCount: 3,
          firstOccurredAtUtc: '2026-12-27T00:00:00Z',
          lastOccurredAtUtc: '2026-12-27T00:05:00Z',
          acknowledgedAtUtc: null,
          resolvedAtUtc: null,
          message: 'timeout spike',
        },
        {
          id: 'inc-acked',
          ruleId: 'rule-2',
          runtimeCode: 'prod-1',
          targetKey: 'worker:nucbox-01',
          severity: 'critical',
          status: 'acked',
          occurrenceCount: 1,
          firstOccurredAtUtc: '2026-12-27T00:00:00Z',
          lastOccurredAtUtc: '2026-12-27T00:02:00Z',
          acknowledgedAtUtc: '2026-12-27T00:03:00Z',
          resolvedAtUtc: null,
          message: 'high memory',
        },
        {
          id: 'inc-resolved',
          ruleId: 'rule-3',
          runtimeCode: 'prod-1',
          targetKey: 'resolved-target',
          severity: 'info',
          status: 'resolved',
          occurrenceCount: 1,
          firstOccurredAtUtc: '2026-12-27T00:00:00Z',
          lastOccurredAtUtc: '2026-12-27T00:01:00Z',
          acknowledgedAtUtc: null,
          resolvedAtUtc: '2026-12-27T00:02:00Z',
          message: 'done',
        },
      ],
      total: 3,
      page: { index: 1, size: 50 },
    } as never)
    vi.mocked(mgAlerts.rules).mockResolvedValue({
      items: [
        { id: 'rule-1', isEnabled: true },
        { id: 'rule-2', isEnabled: false },
      ],
      total: 2,
      page: { index: 1, size: 50 },
    } as never)
    vi.mocked(mgRuns.list).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      httpStatus: 200,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      data: {
        items: [
          {
            run: {
              runId: '1089',
              spiderId: 'gaokao-schools',
              state: 'Running',
              commandRevision: 3,
              discoveredCount: 3082,
              isInputSealed: true,
              startedAtUtc: '2026-12-27T00:00:00Z',
              createdAtUtc: '2026-12-27T00:00:00Z',
            },
            taskCounts: {
              succeededCount: 2968,
              deadCount: 0,
              activeTaskCount: 5,
              totalMaterializedTaskCount: 3082,
            },
          },
        ],
      },
      errorMessage: null,
    })
    vi.mocked(mgSpiders.list).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      httpStatus: 200,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      data: {
        items: [
          {
            spiderId: 'gaokao-schools',
            spiderDisplayNames: { 'gaokao-schools': '高考院校' },
            defaultVersion: '1.1.1',
            operationCount: 2,
            packageId: 'maguire.gaokao',
          },
        ],
      },
      errorMessage: null,
    })
    vi.mocked(mgPlans.list).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      httpStatus: 200,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      data: { items: [] },
      errorMessage: null,
    })
    vi.mocked(mgPackages.list).mockResolvedValue({
      items: [
        { id: 'pkg-1', lifecycleState: 'Loaded' },
      ],
      total: 1,
      page: { index: 1, size: 100 },
    } as never)
    vi.mocked(mgServices.list).mockResolvedValue({
      items: [
        { id: 'svc-1', isEnabled: true },
      ],
      total: 1,
      page: { index: 1, size: 100 },
    } as never)
    vi.mocked(mgTraces.byRun).mockResolvedValue({
      runtimeCode: 'prod-1',
      runId: '1089',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      totalCount: 3085,
      items: [],
      errorMessage: null,
    })
  })

  it('loads real telemetry metrics, datasets, workers, unresolved alerts and run trace counts', async () => {
    const router = await createTestRouter()
    const wrapper = mount(OverviewView, {
      global: {
        plugins: [i18n, router],
        stubs: commonStubs,
      },
    })
    await flushPromises()

    expect(mgDashboard.overview).toHaveBeenCalledTimes(1)
    expect(mgDashboard.trends).toHaveBeenCalledTimes(1)
    expect(mgCalls.summary).toHaveBeenCalledTimes(1)
    expect(mgResults.datasets).toHaveBeenCalledTimes(1)
    expect(mgCluster.topology).toHaveBeenCalledTimes(1)
    expect(mgResources.blocking).toHaveBeenCalledTimes(1)
    expect(mgTraces.byRun).toHaveBeenCalledWith(expect.objectContaining({ runId: '1089', limit: 1 }))

    // 告警请求不得仅过滤 status=open，确保 open+acked 均被展示且排除 resolved
    expect(mgAlerts.incidents).toHaveBeenCalledWith(expect.objectContaining({
      filters: [],
    }))

    const text = wrapper.text()
    expect(text).toContain('2 / 2')
    expect(text).toContain('1,200')
    expect(text).toContain('5,400')
    expect(text).toContain('3,085')
    expect(text).toContain('maguire_runtime')
    expect(text).toContain('worker-nucbox-01')
    expect(text).toContain('spider:gaokao')
    expect(text).toContain('worker:nucbox-01')
    expect(text).not.toContain('resolved-target')
    expect(text).toContain('runtime-health')
    expect(text).toContain('运行中')

    // 确认单次 refreshTick 仅触发一次加载波次（无 2x 重复请求）
    const ctx = useMaguireContext()
    ctx.triggerRefresh()
    await flushPromises()
    expect(mgDashboard.overview).toHaveBeenCalledTimes(2)
  })

  it('shows honest zero-call state instead of fake 100.0% and handles 1.0% rate accurately', async () => {
    vi.mocked(mgCalls.summary).mockResolvedValue({
      windowHours: 24,
      totalCalls: 0,
      succeededCalls: 0,
      failedCalls: 0,
      rejectedCalls: 0,
      asyncJobs: 0,
      successRate: 100,
      avgDurationMs: 0,
      p95DurationMs: 0,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      buckets: [],
    })

    const router = await createTestRouter()
    const wrapper = mount(OverviewView, {
      global: {
        plugins: [i18n, router],
        stubs: commonStubs,
      },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('暂无调用')
    expect(wrapper.text()).not.toContain('100.0%')

    // 当调用量非零且成功率为 1.0（后端 0-100 口径）时不得误判为 100.0%
    vi.mocked(mgCalls.summary).mockResolvedValue({
      windowHours: 24,
      totalCalls: 100,
      succeededCalls: 1,
      failedCalls: 99,
      rejectedCalls: 0,
      asyncJobs: 0,
      successRate: 1.0,
      avgDurationMs: 25,
      p95DurationMs: 50,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      buckets: [],
    })
    useMaguireContext().triggerRefresh()
    await flushPromises()

    expect(wrapper.text()).toContain('1.0%')
    expect(wrapper.text()).not.toContain('100.0%')
  })

  it('renders unreachable banner when configured runtimes exist but none are reachable', async () => {
    vi.mocked(mgDashboard.overview).mockResolvedValue({
      coverage: 'unreachable',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      configuredRuntimes: 1,
      reachableRuntimes: 0,
      activeRuns: null,
      onlineWorkers: null,
      recentFailures: null,
      browserActiveSessions: null,
      openIncidents: 0,
      apiCalls24h: 0,
      apiSuccessRate24h: 100,
      runtimes: [],
    })
    vi.mocked(mgAlerts.incidents).mockResolvedValue({
      items: [],
      total: 0,
      page: { index: 1, size: 50 },
    })

    const router = await createTestRouter()
    const wrapper = mount(OverviewView, {
      global: {
        plugins: [i18n, router],
        stubs: commonStubs,
      },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('当前无可达运行域')
    expect(wrapper.text()).toContain('一切平稳，当前无待处置告警')
  })
})
