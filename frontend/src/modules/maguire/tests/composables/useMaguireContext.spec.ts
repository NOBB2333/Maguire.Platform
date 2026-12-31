import { createPinia, setActivePinia } from 'pinia'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { useMaguireContext } from '@/modules/maguire/composables/useMaguireContext'
import { mgRuntimes } from '~/contracts'

vi.mock('~/contracts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('~/contracts')>()
  return {
    ...actual,
    mgRuntimes: {
      ...actual.mgRuntimes,
      list: vi.fn(),
    },
  }
})

const RUNTIME_ROW = {
  id: 'rt-1',
  runtimeCode: 'prod-cn',
  name: 'Prod CN',
  baseUrl: 'https://mg.example.com',
  authKind: 'ApiKey',
  hasCredential: true,
  isEnabled: true,
  dbEngine: 'PostgreSQL',
  schemaVersion: '7.0.0',
  lastHealthState: 'Healthy',
  capabilitiesJson: '{}',
  lastTestedAtUtc: '2026-12-27T00:00:00Z',
  concurrencyStamp: 's1',
  createdAt: '2026-12-27T00:00:00Z',
  modifiedAt: null,
}

describe('useMaguireContext', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.mocked(mgRuntimes.list).mockReset()
  })

  it('loads runtimes, persists context updates and normalizes queryContext', async () => {
    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [RUNTIME_ROW],
      total: 1,
      page: { index: 1, size: 100 },
    })

    const ctx = useMaguireContext()
    await ctx.loadRuntimes(true)

    expect(ctx.runtimes).toHaveLength(1)
    ctx.setRuntimeCode('prod-cn')
    ctx.setTargetTenantId('  tenant-a  ')
    ctx.setRangeHours('72')
    ctx.setRefreshIntervalSec(5)
    ctx.triggerRefresh()

    expect(ctx.selectedRuntime?.dbEngine).toBe('PostgreSQL')
    expect(ctx.hoursNumber).toBe(72)
    expect(ctx.refreshIntervalSec).toBe(5)
    expect(ctx.refreshTick).toBe(1)
    expect(ctx.queryContext()).toEqual({
      runtimeCode: 'prod-cn',
      targetTenantId: 'tenant-a',
    })
  })

  it('falls back to first enabled runtime when persisted runtime disappears', async () => {
    vi.mocked(mgRuntimes.list).mockResolvedValue({
      items: [RUNTIME_ROW],
      total: 1,
      page: { index: 1, size: 100 },
    })

    const ctx = useMaguireContext()
    ctx.setRuntimeCode('deleted-rt')
    await ctx.loadRuntimes(true)

    expect(ctx.runtimeCode).toBe('prod-cn')
  })
})
