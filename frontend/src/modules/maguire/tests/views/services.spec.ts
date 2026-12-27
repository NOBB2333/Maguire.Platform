import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import ServicesView from '@/modules/maguire/views/services/index.vue'
import { mgRuntimes, mgServices } from '~/contracts'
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
    mgServices: {
      ...actual.mgServices,
      list: vi.fn(),
      sandboxTry: vi.fn(),
    },
  }
})

describe('maguire services view', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    const auth = useAuthStore()
    vi.spyOn(auth, 'can').mockReturnValue(true)

    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [],
      total: 0,
      page: { index: 1, size: 100 },
    })
    vi.mocked(mgServices.list).mockResolvedValue({
      items: [
        {
          id: 'svc-1',
          endpointCode: 'company.profile',
          version: 'v1',
          displayName: 'Company Profile',
          mode: 'StoredQuery',
          runtimeCode: 'prod-1',
          spiderId: 'corp.spider',
          spiderVersion: '1.2.0',
          operationName: 'lookup',
          dataSourceCode: 'ds-1',
          dataScopeJson: '{}',
          fieldProjectionJson: '["id","name"]',
          inputTemplateJson: '{"keyword":"acme"}',
          timeoutMs: 10000,
          isEnabled: true,
          concurrencyStamp: 'c1',
          createdAt: '2026-12-27T00:00:00Z',
          modifiedAt: null,
        },
      ],
      total: 1,
      page: { index: 1, size: 20 },
    })
  })

  it('renders service bindings from generated contracts', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/maguire/services', component: ServicesView },
      ],
    })
    await router.push('/maguire/services')
    await router.isReady()

    const wrapper = mount(ServicesView, {
      global: {
        plugins: [i18n, router],
        stubs: {
          XJsonInput: true,
          XJsonBlock: true,
        },
      },
    })
    await flushPromises()

    expect(mgServices.list).toHaveBeenCalledTimes(1)
    expect(wrapper.text()).toContain('company.profile (v1)')
    expect(wrapper.text()).toContain('corp.spider (1.2.0) / lookup')
  })
})
