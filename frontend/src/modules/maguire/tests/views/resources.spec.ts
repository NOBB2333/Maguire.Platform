/*
 * Copyright (c) 2021-Present XiHanFun and contributors.
 * Licensed under the MIT License. See LICENSE in the project root for license information.
 */

import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import QuotaFlowTree from '@/modules/maguire/components/QuotaFlowTree.vue'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import ResourcesView from '@/modules/maguire/views/resources/index.vue'
import { mgCluster, mgResources, mgRuns, mgRuntimes } from '~/contracts'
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
    mgResources: {
      ...actual.mgResources,
      snapshot: vi.fn(),
      blocking: vi.fn(),
      patchPolicy: vi.fn(),
    },
    mgCluster: {
      ...actual.mgCluster,
      topology: vi.fn(),
    },
    mgRuns: {
      ...actual.mgRuns,
      list: vi.fn(),
    },
  }
})

function makeSnapshot(waitingCount: number) {
  return {
    runtimeCode: 'prod-1',
    coverage: 'complete',
    httpStatus: 200,
    sampledAtUtc: '2026-12-31T00:00:00Z',
    errorMessage: null,
    snapshot: {
      totalHttpInUse: 6,
      totalHttpWaiters: waitingCount,
      totalBrowserProcessCount: 1,
      browserSessions: { activeSessionCount: 2 },
      totalDownloadsInUse: 1,
      currentWorkerBufferedBytes: 12 * 1024 * 1024,
      maxBufferedBytesPerWorker: 512 * 1024 * 1024,
      stages: [
        {
          stage: 'CpuParse',
          limit: 8,
          inUse: 2,
          available: 6,
          waiters: { currentWaiting: 0 },
        },
        {
          stage: 'StorageWrite',
          limit: 4,
          inUse: 1,
          available: 3,
          waiters: { currentWaiting: 0 },
        },
      ],
      scopes: [
        {
          scope: 'Global',
          scopeId: 'global',
          maxConcurrency: 32,
          inUseConcurrency: 6,
          availableConcurrency: 26,
          maxRequestsPerSecond: 20,
          policyRevision: 3,
          enforcementState: 'Enforced',
          primaryWaitCondition: 'None',
          waiters: { currentWaiting: 0, totalWaitCount: 0, cumulativeWaitMs: 0 },
        },
        {
          scope: 'Tenant',
          scopeId: 'acme',
          maxConcurrency: 16,
          inUseConcurrency: 4,
          availableConcurrency: 12,
          policyRevision: 2,
          enforcementState: 'Enforced',
          primaryWaitCondition: 'None',
          waiters: { currentWaiting: 0, totalWaitCount: 0, cumulativeWaitMs: 0 },
        },
        {
          scope: 'Spider',
          scopeId: 'schools.crawl',
          maxConcurrency: 12,
          inUseConcurrency: 4,
          availableConcurrency: 8,
          maxRequestsPerSecond: 5,
          policyRevision: 4,
          enforcementState: 'Enforced',
          primaryWaitCondition: 'None',
          waiters: { currentWaiting: waitingCount, totalWaitCount: waitingCount, cumulativeWaitMs: 0 },
        },
        {
          scope: 'Domain',
          scopeId: 'api.zjzw.cn',
          maxConcurrency: 8,
          inUseConcurrency: 3,
          availableConcurrency: 5,
          maxRequestsPerSecond: 4,
          policyRevision: 1,
          enforcementState: 'Enforced',
          primaryWaitCondition: waitingCount > 0
            ? 'ConcurrencyCap'
            : 'None',
          waiters: { currentWaiting: waitingCount, totalWaitCount: waitingCount, cumulativeWaitMs: 0 },
        },
      ],
    },
  }
}

function makeTopology() {
  return {
    runtimeCode: 'prod-1',
    coverage: 'complete',
    sampledAtUtc: '2026-12-31T00:00:00Z',
    workerCount: 1,
    partitionCount: 0,
    capabilities: {},
    workers: {
      items: [
        { workerId: 'worker-local-01', state: 'Active' },
      ],
    },
    workerActivities: {
      'worker-local-01': {
        workerId: 'worker-local-01',
        state: 'Active',
        totalExecuting: 4,
        totalLeasedPending: 2,
        httpInUse: 6,
        currentWorkerBufferedBytes: 12 * 1024 * 1024,
        maxBufferedBytesPerWorker: 512 * 1024 * 1024,
        isTelemetryStale: false,
        primaryWaitCondition: 'None',
        httpWaiters: { currentWaiting: 0 },
        processSample: {
          workingSetBytes: 256 * 1024 * 1024,
          processCpuPercent: 24.5,
        },
        activities: [
          {
            runId: 'run-701',
            spiderId: 'schools.crawl',
            executing: 4,
            leasedPending: 2,
          },
        ],
      },
    },
    partitions: { items: [] },
    errorMessage: null,
  }
}

describe('maguire resources view & QuotaFlowTree', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    const auth = useAuthStore()
    vi.spyOn(auth, 'can').mockReturnValue(true)

    const ctx = useMaguireContext()
    ctx.setRuntimeCode('prod-1')

    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [
        {
          id: 'rt-1',
          runtimeCode: 'prod-1',
          name: 'Prod One',
          baseUrl: 'https://mg.example.com',
          authKind: 'apikey',
          hasCredential: true,
          isEnabled: true,
          dbEngine: 'PostgreSQL',
          schemaVersion: '7',
          lastHealthState: 'healthy',
          capabilitiesJson: '{}',
          lastTestedAtUtc: '2026-12-31T00:00:00Z',
          concurrencyStamp: 's1',
          createdAt: '2026-12-31T00:00:00Z',
          modifiedAt: null,
        },
      ],
      total: 1,
      page: { index: 1, size: 100 },
    })
    vi.mocked(mgCluster.topology).mockResolvedValue(makeTopology())
    vi.mocked(mgRuns.list).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      httpStatus: 200,
      sampledAtUtc: '2026-12-31T00:00:00Z',
      errorMessage: null,
      data: {
        items: [
          {
            runId: 'run-701',
            spiderId: 'schools.crawl',
            state: 'Running',
            activeTaskCount: 6,
          },
        ],
      },
    })
  })

  it('renders live multi-layer quota tree and emits editScope when clicking a node', async () => {
    const snap = makeSnapshot(0).snapshot
    const wrapper = mount(QuotaFlowTree, {
      props: {
        snapshot: snap,
        topology: makeTopology(),
        runs: [
          {
            runId: 'run-701',
            spiderId: 'schools.crawl',
            spiderVersion: '1.0.0',
            state: 'Running',
            pauseMode: '',
            commandRevision: 1,
            discoveredCount: 10,
            duplicateCount: 0,
            isInputSealed: true,
            sourceKind: 'Manual',
            planId: '',
            startedAtUtc: '',
            createdAtUtc: '',
            succeededCount: 4,
            deadCount: 0,
            activeTaskCount: 6,
            totalMaterializedTaskCount: 10,
            raw: {},
          },
        ],
        canManage: true,
        hasExplicitRuntime: true,
      },
      global: {
        plugins: [i18n],
      },
    })

    const text = wrapper.text()
    expect(text).toContain('6 / 32')
    expect(text).toContain('acme')
    expect(text).toContain('schools.crawl')
    expect(text).toContain('run-701')
    expect(text).toContain('api.zjzw.cn')
    expect(text).toContain('CpuParse')
    expect(text).toContain('worker-local-01')

    const domainBtn = wrapper.findAll('button').find(btn => btn.text().includes('api.zjzw.cn'))
    expect(domainBtn).toBeDefined()
    await domainBtn!.trigger('click')
    expect(wrapper.emitted('editScope')?.[0]?.[0]).toMatchObject({
      scope: 'Domain',
      scopeId: 'api.zjzw.cn',
    })
  })

  it('shows healthy status instead of empty chart when all waiting counts are 0', async () => {
    vi.mocked(mgResources.snapshot).mockResolvedValue(makeSnapshot(0))
    vi.mocked(mgResources.blocking).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-31T00:00:00Z',
      errorMessage: null,
      waiterCount: 0,
      queueWaitMs: 0,
      browserActiveSessions: 2,
      entries: [
        {
          scope: 'Domain',
          scopeId: 'api.zjzw.cn',
          enforcementState: 'Enforced',
          primaryWaitCondition: 'None',
          currentWaiting: 0,
          totalWaitCount: 0,
          cumulativeWaitMs: 0,
          inUseConcurrency: 3,
          maxConcurrency: 8,
        },
      ],
      rawSnapshot: null,
    })

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/resources', component: ResourcesView },
      ],
    })
    await router.push('/maguire/resources')
    await router.isReady()

    const wrapper = mount(ResourcesView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhCartesianChartRoot: {
            props: ['yAxis', 'data'],
            template: '<div data-testid="blocking-chart" :data-ticks="JSON.stringify(yAxis?.ticks ?? [])" />',
          },
          DomainPolicyPanel: true,
        },
      },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="blocking-chart"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('api.zjzw.cn · 3 / 8')
  })

  it('renders integer-tick blocking chart when waiting count > 0', async () => {
    vi.mocked(mgResources.snapshot).mockResolvedValue(makeSnapshot(3))
    vi.mocked(mgResources.blocking).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-31T00:00:00Z',
      errorMessage: null,
      waiterCount: 3,
      queueWaitMs: 1200,
      browserActiveSessions: 2,
      entries: [
        {
          scope: 'Domain',
          scopeId: 'api.zjzw.cn',
          enforcementState: 'Enforced',
          primaryWaitCondition: 'ConcurrencyCap',
          currentWaiting: 3,
          totalWaitCount: 5,
          cumulativeWaitMs: 4200,
          inUseConcurrency: 8,
          maxConcurrency: 8,
        },
      ],
      rawSnapshot: null,
    })

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/resources', component: ResourcesView },
      ],
    })
    await router.push('/maguire/resources')
    await router.isReady()

    const wrapper = mount(ResourcesView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhCartesianChartRoot: {
            props: ['yAxis', 'data'],
            template: '<div data-testid="blocking-chart" :data-ticks="JSON.stringify(yAxis?.ticks ?? [])" />',
          },
          DomainPolicyPanel: true,
        },
      },
    })
    await flushPromises()

    const chart = wrapper.find('[data-testid="blocking-chart"]')
    expect(chart.exists()).toBe(true)
    expect(JSON.parse(chart.attributes('data-ticks') ?? '[]')).toEqual([0, 1, 2, 3])
  })
})
