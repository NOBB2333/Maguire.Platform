import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import ClusterView from '@/modules/maguire/views/cluster/index.vue'
import { mgCluster, mgRuntimes } from '~/contracts'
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
    mgCluster: {
      ...actual.mgCluster,
      topology: vi.fn(),
      drainPreview: vi.fn(),
      drain: vi.fn(),
    },
  }
})

describe('maguire cluster view', () => {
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
          lastTestedAtUtc: '2026-12-27T00:00:00Z',
          concurrencyStamp: 's1',
          createdAt: '2026-12-27T00:00:00Z',
          modifiedAt: null,
        },
      ],
      total: 1,
      page: { index: 1, size: 100 },
    })
    vi.mocked(mgCluster.topology).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      workerCount: 1,
      partitionCount: 1,
      capabilities: {},
      workers: {
        items: [
          {
            workerId: 'worker-alpha',
            state: 'Online',
          },
        ],
      },
      workerActivities: {
        'worker-alpha': {
          workerId: 'worker-alpha',
          state: 'Online',
          totalExecuting: 12,
          totalLeasedPending: 3,
          isTelemetryStale: false,
          childProcessTreeRssBytes: 256 * 1024 * 1024,
          processSample: {
            workingSetBytes: 512 * 1024 * 1024,
            cpuPercent: 35.5,
            gen2CollectionCount: 4,
          },
          volumeSample: {
            totalBytes: 1000,
            availableBytes: 580,
          },
          activities: [
            {
              runId: 'run-101',
              spiderId: 'news.spider',
              executing: 12,
              leasedPending: 3,
            },
          ],
        },
      },
      partitions: {
        items: [
          {
            partitionId: 'p-0',
            ownerWorkerId: 'worker-alpha',
            ownerEpoch: 9,
            phase: 'Active',
          },
        ],
      },
      errorMessage: null,
    })
  })

  it('renders real workerActivities telemetry and HRW partition epoch/phase', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/cluster', component: ClusterView },
      ],
    })
    await router.push('/maguire/cluster')
    await router.isReady()

    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
          XhHeatmapRoot: true,
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    expect(mgCluster.topology).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('worker-alpha')
    expect(wrapper.text()).toContain('512 MB (+256 MB)')
    expect(wrapper.text()).toContain('p-0')
    expect(wrapper.text()).toContain('Active')
  })

  it('blocks drain confirmation when drainPreview fails', async () => {
    vi.mocked(mgCluster.drainPreview).mockRejectedValue(new Error('preview failed'))

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/cluster', component: ClusterView },
      ],
    })
    await router.push('/maguire/cluster')
    await router.isReady()

    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
          XhHeatmapRoot: true,
          XJsonBlock: true,
          XEditModal: {
            props: ['show', 'saveDisabled'],
            template: '<div v-if="show" data-testid="drain-modal" :data-disabled="String(saveDisabled)"><slot /></div>',
          },
        },
      },
    })
    await flushPromises()

    const drainBtn = wrapper.findAll('button').find(btn => btn.text().includes(i18n.global.t('maguire.cluster.drain_btn')))
    expect(drainBtn).toBeDefined()
    await drainBtn!.trigger('click')
    await flushPromises()

    expect(mgCluster.drainPreview).toHaveBeenCalledTimes(1)
    const modal = wrapper.find('[data-testid="drain-modal"]')
    expect(modal.exists()).toBe(true)
    expect(modal.attributes('data-disabled')).toBe('true')
    expect(mgCluster.drain).not.toHaveBeenCalled()
  })
})
