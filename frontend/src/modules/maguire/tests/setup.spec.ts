import { describe, expect, it, vi } from 'vitest'

const registerModuleLocales = vi.fn()
vi.mock('~/locales', () => ({
  registerModuleLocales,
}))

describe('maguire setup', () => {
  it('registers all 10 locale modules via registerModuleLocales', async () => {
    const { default: setup } = await import('@/modules/maguire/setup')
    setup()
    expect(registerModuleLocales).toHaveBeenCalledTimes(1)
    const loaders = registerModuleLocales.mock.calls[0]?.[0] as Record<string, unknown>
    expect(Object.keys(loaders)).toHaveLength(10)
    expect(Object.keys(loaders)).toContain('./locales/zh-CN.ts')
    expect(Object.keys(loaders)).toContain('./locales/en-US.ts')
  })
})
