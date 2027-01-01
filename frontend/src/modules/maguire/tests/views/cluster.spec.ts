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
      rebalance: vi.fn(),
    },
  }
})

/** 构造用于集群视图测试的路由实例 */
async function createTestRouter() {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/maguire/cluster', component: ClusterView },
    ],
  })
  await router.push('/maguire/cluster')
  await router.isReady()
  return router
}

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
            zone: 'cn-east',
            state: 'Online',
          },
        ],
      },
      workerActivities: {
        'worker-alpha': {
          workerId: 'worker-alpha',
          state: 'Online',
          isStale: false,
          lastSeenUtc: new Date().toISOString(),
          totalExecuting: 12,
          totalLeasedPending: 3,
          httpInUse: 8,
          browserSlotsInUse: 2,
          isTelemetryStale: false,
          childProcessTreeRssBytes: 256 * 1024 * 1024,
          plugins: [
            { packageId: 'news.pkg', version: '1.0.0', state: 'Loaded' },
          ],
          processSample: {
            workingSetBytes: 512 * 1024 * 1024,
            processCpuPercent: 35.5,
            gcHeapSizeBytes: 128 * 1024 * 1024,
            gcGen2Delta: 4,
          },
          volumeSample: {
            totalSizeBytes: 1000,
            availableFreeBytes: 580,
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
    vi.mocked(mgCluster.rebalance).mockResolvedValue({
      runtimeCode: 'prod-1',
      httpStatus: 200,
      sampledAtUtc: '2026-12-27T00:00:00Z',
      data: {
        rebalancedCount: 2,
        activeWorkerCount: 2,
        partitionCount: 4,
      },
    })
  })

  it('renders KPI cards, real processSample telemetry, zone badge, shard balance bars, and live execution graph when active', async () => {
    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: {
            template: '<div data-testid="live-graph" />',
          },
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    expect(mgCluster.topology).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('worker-alpha')
    expect(wrapper.text()).toContain('cn-east')
    expect(wrapper.text()).toContain('35.5%')
    expect(wrapper.text()).toContain('512 MB (+256 MB)')
    expect(wrapper.text()).toContain('128 MB')
    expect(wrapper.text()).toContain('12 / 3')
    expect(wrapper.text()).toContain('news.spider')
    expect(wrapper.text()).toContain('p-0')
    expect(wrapper.text()).toContain('Epoch 9')
    expect(wrapper.text()).toContain('Active')
    expect(wrapper.text()).toContain(i18n.global.t('maguire.cluster.shard_balance_title'))
    expect(wrapper.text()).toContain(i18n.global.t('maguire.cluster.shard_count_badge', { count: 1, pct: 100 }))
    // 有活跃任务连线时渲染实时执行连线图
    expect(wrapper.find('[data-testid="live-graph"]').exists()).toBe(true)

    // 展开节点遥测明细表后验证 GC Gen2 与磁盘列真实数值
    const toggleBtn = wrapper.findAll('button').find(btn =>
      btn.text().includes(i18n.global.t('maguire.cluster.telemetry_table_toggle_show')),
    )
    expect(toggleBtn).toBeDefined()
    await toggleBtn!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('42.0%')
    expect(wrapper.text()).toContain('4')
  })

  it('hides the force graph and shows an idle hint when there are no active tasks', async () => {
    vi.mocked(mgCluster.topology).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      workerCount: 2,
      partitionCount: 2,
      capabilities: {},
      workers: {
        items: [
          { workerId: 'worker-alpha', state: 'Online' },
          { workerId: 'worker-beta', state: 'Online' },
        ],
      },
      workerActivities: {
        'worker-alpha': {
          workerId: 'worker-alpha',
          state: 'Online',
          totalExecuting: 0,
          totalLeasedPending: 0,
          plugins: [
            { packageId: 'pkg-a', version: '1.0.0', state: 'Loaded' },
            { packageId: 'pkg-b', version: '2.0.0', state: 'Loaded' },
          ],
          processSample: {
            workingSetBytes: 256 * 1024 * 1024,
            processCpuPercent: 1.2,
            gcGen2Delta: 0,
          },
          activities: [],
        },
      },
      partitions: {
        items: [
          {
            partitionId: 'p-0',
            ownerWorkerId: 'worker-alpha',
            ownerEpoch: 1,
            phase: 'Active',
          },
          {
            partitionId: 'p-1',
            ownerWorkerId: 'worker-beta',
            ownerEpoch: 1,
            phase: 'Active',
          },
        ],
      },
      errorMessage: null,
    })

    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: {
            template: '<div data-testid="live-graph" />',
          },
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="live-graph"]').exists()).toBe(false)
    expect(wrapper.text()).toContain(i18n.global.t('maguire.cluster.graph_idle_hint'))
    expect(wrapper.text()).toContain(i18n.global.t('maguire.cluster.worker_idle_loaded', { count: 2 }))
  })

  it('blocks drain confirmation when drainPreview fails', async () => {
    vi.mocked(mgCluster.drainPreview).mockRejectedValue(new Error('preview failed'))

    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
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

  it('triggers HRW rebalance and refreshes cluster topology', async () => {
    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    const rebalanceBtn = wrapper.findAll('button').find(btn =>
      btn.text().includes(i18n.global.t('maguire.cluster.rebalance_btn')),
    )
    expect(rebalanceBtn).toBeDefined()
    await rebalanceBtn!.trigger('click')
    await flushPromises()

    expect(mgCluster.rebalance).toHaveBeenCalledTimes(1)
    expect(mgCluster.rebalance).toHaveBeenCalledWith({ runtimeCode: 'prod-1' })
    expect(mgCluster.topology).toHaveBeenCalledTimes(2)
  })

  it('filters workers by keyword and auto-switches to high-density table when more than 8 workers exist', async () => {
    const manyWorkers = Array.from({ length: 10 }, (_, idx) => ({
      workerId: `worker-node-${String(idx + 1).padStart(2, '0')}`,
      zone: idx < 5
        ? 'cn-east'
        : 'cn-west',
      state: idx === 9
        ? 'Draining'
        : 'Online',
    }))
    vi.mocked(mgCluster.topology).mockResolvedValue({
      runtimeCode: 'prod-1',
      coverage: 'complete',
      sampledAtUtc: '2026-12-27T00:00:00Z',
      workerCount: 10,
      partitionCount: 4,
      capabilities: {},
      workers: { items: manyWorkers },
      workerActivities: {},
      partitions: {
        items: [
          {
            partitionId: 'p-0',
            ownerWorkerId: 'worker-node-01',
            ownerEpoch: 1,
            phase: 'Active',
          },
          {
            partitionId: 'p-1',
            ownerWorkerId: 'worker-node-02',
            ownerEpoch: 1,
            phase: 'Active',
          },
          {
            partitionId: 'p-2',
            ownerWorkerId: 'worker-node-06',
            ownerEpoch: 1,
            phase: 'Active',
          },
          {
            partitionId: 'p-3',
            ownerWorkerId: 'worker-node-07',
            ownerEpoch: 1,
            phase: 'Active',
          },
        ],
      },
      errorMessage: null,
    })

    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    // 超过 8 台节点时默认切至高密度列表视图（不渲染卡片容器）
    expect(wrapper.find('.mg-worker-grid').exists()).toBe(false)
    expect(wrapper.text()).toContain('worker-node-01')
    expect(wrapper.text()).toContain('cn-west')

    // 手动切回卡片视图并按区域关键字搜索过滤
    const viewSegmented = wrapper.findComponent({ name: 'XhRadioGroupRoot' })
    expect(viewSegmented.exists()).toBe(true)
    viewSegmented.vm.$emit('value-change', { value: 'cards' })
    await flushPromises()
    expect(wrapper.find('.mg-worker-grid').exists()).toBe(true)
    expect(wrapper.findAll('.mg-worker-card')).toHaveLength(10)

    const searchInput = wrapper.find(`input[placeholder="${i18n.global.t('maguire.cluster.filter_search_placeholder')}"]`)
    expect(searchInput.exists()).toBe(true)
    await searchInput.setValue('cn-west')
    await flushPromises()
    expect(wrapper.findAll('.mg-worker-card')).toHaveLength(5)
  })

  it('opens worker onboarding wizard, infers :5203 gRPC URL, and switches between native and docker commands', async () => {
    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [
        {
          id: 'rt-1',
          runtimeCode: 'prod-1',
          name: 'Prod One',
          baseUrl: 'http://10.0.0.12:5202',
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

    const router = await createTestRouter()
    const wrapper = mount(ClusterView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XhGraphChartRoot: true,
          XJsonBlock: true,
          XhDialogRoot: {
            props: ['open'],
            template: '<div v-if="open" data-testid="onboard-dialog"><slot /></div>',
          },
          XhDialogContent: { template: '<div><slot /></div>' },
          XhDialogHeader: { template: '<div><slot /></div>' },
          XhDialogTitle: { template: '<div><slot /></div>' },
          XhDialogBody: { template: '<div><slot /></div>' },
          XhDialogFooter: { template: '<div><slot /></div>' },
        },
      },
    })
    await flushPromises()

    const onboardBtn = wrapper.findAll('button').find(btn =>
      btn.text().includes(i18n.global.t('maguire.cluster.onboard_btn')),
    )
    expect(onboardBtn).toBeDefined()
    await onboardBtn!.trigger('click')
    await flushPromises()

    const dialog = wrapper.find('[data-testid="onboard-dialog"]')
    expect(dialog.exists()).toBe(true)
    const cmdText = dialog.find('pre').text()
    expect(cmdText).toContain('./Maguire.Host --role Worker')
    expect(cmdText).toContain('--worker-id worker-node-03')
    expect(cmdText).toContain('--zone cn-east')
    expect(cmdText).toContain('--coordinator-grpc http://10.0.0.12:5203')

    const modeSegmented = dialog.findComponent({ name: 'XhRadioGroupRoot' })
    expect(modeSegmented.exists()).toBe(true)
    modeSegmented.vm.$emit('value-change', { value: 'docker' })
    await flushPromises()
    const dockerCmd = dialog.find('pre').text()
    expect(dockerCmd).toContain('docker run -d --name maguire-worker-node-03')
    expect(dockerCmd).toContain('MAGUIRE_COORDINATOR_GRPC_URL=http://10.0.0.12:5203')
  })
})
