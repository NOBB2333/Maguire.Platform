import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import HttpTraceInspector from '@/modules/maguire/components/HttpTraceInspector.vue'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import { mgTraces } from '~/contracts'
import { i18n } from '~/locales'
import { useAuthStore } from '~/stores'

vi.mock('~/contracts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('~/contracts')>()
  return {
    ...actual,
    mgTraces: {
      ...actual.mgTraces,
      byRun: vi.fn(),
      byTask: vi.fn(),
      get: vi.fn(),
    },
  }
})

function makeTrace(exchangeId: string, taskId: string) {
  return {
    exchangeId,
    runId: '1668',
    taskId,
    attemptEpoch: 1,
    hopIndex: 0,
    workerId: 'worker-local-01',
    scheme: 'https',
    method: 'GET',
    url: `https://example.com/${taskId}`,
    originHost: 'example.com',
    finalUrl: `https://example.com/${taskId}`,
    statusCode: 200,
    requestContentType: null,
    requestBytes: 0,
    responseContentType: 'application/json',
    responseBytes: 128,
    startedAtUtc: '2027-01-01T00:00:00Z',
    completedAtUtc: '2027-01-01T00:00:01Z',
    admissionWaitMs: 10,
    connectHeadersMs: 20,
    bodyReadMs: 5,
    durationMs: 35,
    errorCategory: null,
    errorMessage: null,
  }
}

describe('httpTraceInspector', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
    setActivePinia(createPinia())
    const auth = useAuthStore()
    auth.permissions = {
      permissions: ['maguire.mg-traces.read'],
      roles: [],
      menus: [],
    } as unknown as typeof auth.permissions
    const ctx = useMaguireContext()
    ctx.setRuntimeCode('prod-pg16-local')
    vi.mocked(mgTraces.byRun).mockReset()
    vi.mocked(mgTraces.byTask).mockReset()
    vi.mocked(mgTraces.get).mockReset()
  })

  it('fetches immediately for clicked taskId and ignores stale unfiltered responses', async () => {
    let resolveUnfiltered!: (val: unknown) => void
    const slowUnfiltered = new Promise((resolve) => {
      resolveUnfiltered = resolve
    })

    vi.mocked(mgTraces.byRun).mockImplementation(async (req) => {
      if (!req.taskId) {
        return await slowUnfiltered as Awaited<ReturnType<typeof mgTraces.byRun>>
      }
      return {
        runtimeCode: 'prod-pg16-local',
        runId: req.runId,
        coverage: 'complete',
        sampledAtUtc: '2027-01-01T00:00:01Z',
        totalCount: 1,
        items: [
          makeTrace('ex-2', req.taskId),
        ],
        errorMessage: null,
      }
    })

    const wrapper = mount(HttpTraceInspector, {
      props: {
        runId: '1668',
        taskId: null,
      },
      global: {
        plugins: [i18n],
      },
    })

    await wrapper.setProps({ taskId: '18202' })
    await flushPromises()

    expect(wrapper.text()).toContain('Task: 18202')
    expect(wrapper.text()).toContain('example.com/18202')

    resolveUnfiltered({
      runtimeCode: 'prod-pg16-local',
      runId: '1668',
      coverage: 'complete',
      sampledAtUtc: '2027-01-01T00:00:01Z',
      totalCount: 2,
      items: [
        makeTrace('ex-1', '18201'),
        makeTrace('ex-9', '18209'),
      ],
      errorMessage: null,
    })
    await flushPromises()

    expect(wrapper.text()).toContain('example.com/18202')
    expect(wrapper.text()).not.toContain('example.com/18209')
  })

  it('shows explanatory empty text when a task has zero direct HTTP traces', async () => {
    vi.mocked(mgTraces.byRun).mockResolvedValue({
      runtimeCode: 'prod-pg16-local',
      runId: '1089',
      coverage: 'complete',
      sampledAtUtc: '2027-01-01T00:00:01Z',
      totalCount: 0,
      items: [],
      errorMessage: null,
    })

    const wrapper = mount(HttpTraceInspector, {
      props: {
        runId: '1089',
        taskId: '6209',
      },
      global: {
        plugins: [i18n],
      },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('Task: 6209')
    expect(wrapper.text()).toContain('No HTTP requests were sent directly by this task')
    expect(wrapper.text()).toContain('Clear task filter')
  })

  it('clears list and detail state immediately when trace read permission is revoked', async () => {
    const auth = useAuthStore()
    auth.permissions = {
      permissions: ['maguire.mg-traces.read'],
      roles: [],
      menus: [],
    } as unknown as typeof auth.permissions

    vi.mocked(mgTraces.byRun).mockResolvedValue({
      runtimeCode: 'prod-pg16-local',
      runId: '1668',
      coverage: 'complete',
      sampledAtUtc: '2027-01-01T00:00:01Z',
      totalCount: 1,
      items: [
        makeTrace('ex-10', '18202'),
      ],
      errorMessage: null,
    })

    let resolveDetail!: (val: unknown) => void
    const pendingDetail = new Promise<unknown>((resolve) => {
      resolveDetail = resolve
    })
    vi.mocked(mgTraces.get).mockReturnValue(pendingDetail as ReturnType<typeof mgTraces.get>)

    const wrapper = mount(HttpTraceInspector, {
      props: {
        runId: '1668',
        taskId: '18202',
        initialExchangeId: 'ex-10',
      },
      global: {
        plugins: [i18n],
      },
    })
    await flushPromises()
    expect(wrapper.text()).toContain('example.com/18202')

    auth.permissions = null
    await flushPromises()

    resolveDetail({
      ...makeTrace('ex-10', '18202'),
      runtimeCode: 'prod-pg16-local',
      coverage: 'complete',
      sampledAtUtc: '2027-01-01T00:00:01Z',
      requestHeaders: {},
      responseHeaders: {},
      requestBodyTruncated: false,
      responseBodyTruncated: false,
    })
    await flushPromises()

    expect(wrapper.text()).not.toContain('example.com/18202')
    expect(wrapper.text()).toContain('maguire.mg-traces.read')
  })

  it('enables URL decoding by default for trace URLs', async () => {
    const encodedTrace = {
      ...makeTrace('ex-enc', '18202'),
      url: 'https://example.com/search?q=%E6%B8%85%E5%8D%8E%E5%A4%A7%E5%AD%A6',
      finalUrl: 'https://example.com/search?q=%E6%B8%85%E5%8D%8E%E5%A4%A7%E5%AD%A6',
    }
    vi.mocked(mgTraces.byRun).mockResolvedValue({
      runtimeCode: 'prod-pg16-local',
      runId: '1668',
      coverage: 'complete',
      sampledAtUtc: '2027-01-01T00:00:01Z',
      totalCount: 1,
      items: [encodedTrace],
      errorMessage: null,
    })

    const wrapper = mount(HttpTraceInspector, {
      props: {
        runId: '1668',
        taskId: null,
      },
      global: {
        plugins: [i18n],
      },
    })
    await flushPromises()

    expect(wrapper.text()).toContain('example.com/search?q=清华大学')
    expect(wrapper.text()).not.toContain('%E6%B8%85%E5%8D%8E')
  })
})
