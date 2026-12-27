import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import OverviewView from '@/modules/maguire/views/overview/index.vue'
import { mgAlerts, mgDashboard, mgRuns, mgRuntimes } from '~/contracts'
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
    mgAlerts: {
      ...actual.mgAlerts,
      incidents: vi.fn(),
    },
    mgRuns: {
      ...actual.mgRuns,
      list: vi.fn(),
    },
  }
})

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
      openIncidents: 1,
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
          targetTenantId: 'default',
          metricName: 'discoveries',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:00:00Z',
          sampleCount: 1,
          latestValue: 100,
          minValue: 100,
          maxValue: 100,
          deltaValue: 100,
        },
        {
          runtimeCode: 'prod-1',
          targetTenantId: 'default',
          metricName: 'completions',
          dimensionKey: 'all',
          bucketUtc: '2026-12-27T00:00:00Z',
          sampleCount: 1,
          latestValue: 60,
          minValue: 60,
          maxValue: 60,
          deltaValue: 60,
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
          schemaVersion: '7',
          latencyMs: 24,
          lastTestedAtUtc: '2026-12-27T00:00:00Z',
          errorMessage: null,
        },
      ],
    })
    vi.mocked(mgAlerts.incidents).mockResolvedValue({
      items: [],
      total: 0,
      page: { index: 1, size: 8 },
    })
    vi.mocked(mgRuns.list).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      httpStatus: 200,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      data: {
        items: [
          {
            run: {
              runId: 'run-99',
              spiderId: 'news.spider',
              state: 'Running',
              commandRevision: 3,
              discoveredCount: 100,
              isInputSealed: true,
              startedAtUtc: '2026-12-27T00:00:00Z',
              createdAtUtc: '2026-12-27T00:00:00Z',
            },
            taskCounts: {
              succeededCount: 80,
              deadCount: 1,
              activeTaskCount: 5,
              totalMaterializedTaskCount: 86,
            },
          },
        ],
      },
      errorMessage: null,
    })
  })

  it('loads overview KPIs, real output stats, runtime-health coverage and nested Host runs', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/overview', component: OverviewView },
        {
          path: '/maguire/runs',
          component: { template: '<div />' },
        },
      ],
    })
    await router.push('/maguire/overview')
    await router.isReady()

    const wrapper = mount(OverviewView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhCartesianChartRoot: true,
          XhPieChartRoot: true,
        },
      },
    })
    await flushPromises()

    expect(mgDashboard.overview).toHaveBeenCalledTimes(1)
    expect(mgDashboard.trends).toHaveBeenCalledTimes(1)
    expect(mgDashboard.outputStats).toHaveBeenCalledTimes(1)
    expect(mgDashboard.coverage).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('2 / 2')
    expect(wrapper.text()).toContain('1,200')
    expect(wrapper.text()).toContain('run-99')
    expect(wrapper.text()).toContain('5,400')
    expect(wrapper.text()).toContain('runtime-health')

    // 确认单次 refreshTick 仅触发一次加载波次（无 2x 重复请求）
    const ctx = useMaguireContext()
    ctx.triggerRefresh()
    await flushPromises()
    expect(mgDashboard.overview).toHaveBeenCalledTimes(2)
  })
})
